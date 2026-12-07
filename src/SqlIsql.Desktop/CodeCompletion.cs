using System.Data.Common;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;

namespace SqlIsql.Desktop;

/// <summary>
/// Object-name completion for one query tab (SQL Server and SQL Anywhere): while the user types a table, view,
/// procedure or function name a hint list appears; Enter or Tab completes the selected name.
/// </summary>
public sealed partial class CodeCompletion
{
    private sealed record Obj(string Schema, string Name, string Kind);

    private sealed class Item(string name, string insert, string description) : ICompletionData
    {
        public ImageSource? Image => null;
        public string Text => name;
        public object Content => name;
        public object Description => description;
        public double Priority => 0;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            // Typing a space or punctuation only closes the list; completion is Enter or Tab.
            if (insertionRequestEventArgs is TextCompositionEventArgs) return;
            textArea.Document.Replace(completionSegment, insert);
        }
    }

    private const int MinPrefix = 2;
    private const int MaxItems = 300;

    private static readonly string[] SqlServerSql =
    [
        "SELECT s.name, o.name, o.type FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id " +
        "WHERE o.type IN ('U','V','P','PC','FN','IF','TF','FS','FT')"
    ];

    private const string AsaSql =
        "SELECT u.user_name, t.table_name, t.table_type FROM SYS.SYSTABLE t JOIN SYS.SYSUSER u ON u.user_id = t.creator WHERE t.table_type IN ('BASE','VIEW') " +
        "UNION ALL SELECT u.user_name, p.proc_name, 'PROC' FROM SYS.SYSPROCEDURE p JOIN SYS.SYSUSER u ON u.user_id = p.creator";

    [GeneratedRegex(@"\b(create|drop|alter)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DdlRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_@#$]*$")]
    private static partial Regex PlainNameRegex();

    [GeneratedRegex(@"--[^\r\n]*|/\*.*?\*/|'(?:[^']|'')*'", RegexOptions.Singleline)]
    private static partial Regex NoiseRegex();

    [GeneratedRegex(@"\b(from|join|into|update|table|view|exec|execute|call|procedure|proc|function|trigger|exists)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ObjectKeywordRegex();

    [GeneratedRegex(@"\b(select|from|where|group|order|having|join|on|set|values|union|into|update|using|and|or)\b", RegexOptions.IgnoreCase | RegexOptions.RightToLeft)]
    private static partial Regex ClauseRegex();

    /// <summary>True when the text before the word is a spot where a table, view, procedure or function name belongs (after FROM, JOIN, INTO, UPDATE, EXEC, ... or a comma in a FROM list).</summary>
    private bool ExpectsObjectName(int wordStart)
    {
        var doc = _tab.Editor.Document;
        var from = Math.Max(0, wordStart - 2000);
        var before = NoiseRegex().Replace(doc.GetText(from, wordStart - from), " ").TrimEnd();
        if (before.Length == 0) return false;
        if (ObjectKeywordRegex().IsMatch(before)) return true;
        if (before[^1] != ',') return false;
        var m = ClauseRegex().Match(before);
        return m.Success && m.Value.Equals("from", StringComparison.OrdinalIgnoreCase);
    }

    private readonly QueryTab _tab;
    private readonly Func<bool> _enabled;
    private List<Obj>? _objects;
    private string? _loadedKey;
    private bool _stale;
    private DateTime _retryAfter = DateTime.MinValue;
    private Task? _load;
    private CompletionWindow? _window;

    public CodeCompletion(QueryTab tab, Func<bool> enabled)
    {
        _tab = tab;
        _enabled = enabled;
        tab.Editor.TextArea.TextEntered += (_, e) => OnTextEntered(e);
        tab.Editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                _ = ShowAsync(manual: true);
            }
        };
    }

    /// <summary>Completes when any metadata load in progress has finished, so queries don't overlap it on the session.</summary>
    public Task WhenIdle => _load ?? Task.CompletedTask;

    /// <summary>Forces a metadata reload on next use when the executed SQL may have changed the schema.</summary>
    public void MarkStale(string sql)
    {
        if (DdlRegex().IsMatch(sql)) _stale = true;
    }

    private string? CurrentKey() => _tab.Asa is not null ? "asa" : _tab.Session?.CurrentDatabase ?? "";

    private void OnTextEntered(TextCompositionEventArgs e)
    {
        if (e.Text.Length != 1) return;
        var c = e.Text[0];
        if (_window is not null) _tab.Editor.Dispatcher.BeginInvoke(new Action(CloseIfStale), System.Windows.Threading.DispatcherPriority.Background);
        if (char.IsLetterOrDigit(c) || c == '_' || c == '.') _ = ShowAsync(manual: false);
    }

    /// <summary>Closes the list once it has nothing left to offer, so no empty popup lingers while typing.</summary>
    private void CloseIfStale()
    {
        if (_window is not { } w) return;
        var empty = w.CompletionList.ListBox is { } lb && lb.Items.Count == 0;
        var moved = Word() is not { } cur || cur.Start != w.StartOffset;
        var exact = w.CompletionList.ListBox is { Items.Count: 1 } one
            && one.Items[0] is ICompletionData d && Word() is { } cw && d.Text.Equals(cw.Prefix, StringComparison.OrdinalIgnoreCase);
        if (empty || moved || exact) w.Close();
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$';

    private async Task ShowAsync(bool manual)
    {
        if (!_enabled() || _window is not null || (_tab.Asa is null && _tab.Session is null)) return;
        if (Word() is null) return;
        if (!await EnsureLoadedAsync() || _window is not null || !_enabled()) return;

        // The user may have kept typing while the metadata loaded.
        if (Word() is not { } w) return;
        var (segStart, qualifier, prefix) = w;
        if (!manual && qualifier is null && prefix.Length < MinPrefix) return;
        if (qualifier is null && prefix.Length > 0 && char.IsDigit(prefix[0])) return;
        if (!manual && qualifier is null && !ExpectsObjectName(segStart)) return;

        var matches = _objects!
            .Where(o => (qualifier is null || o.Schema.Equals(qualifier, StringComparison.OrdinalIgnoreCase))
                        && o.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Schema, StringComparer.OrdinalIgnoreCase)
            .Take(MaxItems).ToList();
        if (matches.Count == 0 || (matches.Count == 1 && matches[0].Name.Equals(prefix, StringComparison.OrdinalIgnoreCase))) return;

        var window = new CompletionWindow(_tab.Editor.TextArea) { StartOffset = segStart, CloseWhenCaretAtBeginning = false };
        foreach (var o in matches)
        {
            var insert = PlainNameRegex().IsMatch(o.Name) ? o.Name : Quote(o.Name);
            window.CompletionList.CompletionData.Add(new Item(o.Name, insert, $"{o.Schema}.{o.Name}  ({o.Kind})"));
        }

        window.CompletionList.SelectItem(prefix);
        if (window.CompletionList.SelectedItem is null) window.CompletionList.SelectedItem = window.CompletionList.CompletionData[0];
        _window = window;
        window.Closed += (_, _) => _window = null;
        window.Show();
    }

    private string Quote(string name) => _tab.Asa is not null ? "\"" + name.Replace("\"", "\"\"") + "\"" : "[" + name.Replace("]", "]]") + "]";

    /// <summary>The identifier being typed: where its last part starts, an optional owner before the dot, and the part typed so far.</summary>
    private (int Start, string? Qualifier, string Prefix)? Word()
    {
        var editor = _tab.Editor;
        var doc = editor.Document;
        var caret = editor.CaretOffset;
        var line = doc.GetLineByOffset(caret);
        var lineText = doc.GetText(line.Offset, caret - line.Offset);

        var i = lineText.Length;
        while (i > 0 && (IsWordChar(lineText[i - 1]) || lineText[i - 1] == '.')) i--;
        var word = lineText[i..];
        if (word.Length == 0) return null;

        // Stay quiet inside string literals and line comments.
        var before = lineText[..i];
        if (before.Count(ch => ch == '\'') % 2 == 1 || before.Contains("--") || lineText.Contains("--")) return null;

        var dot = word.LastIndexOf('.');
        if (dot < 0) return (line.Offset + i, null, word);
        var owner = word[..dot];
        var ownerPart = owner[(owner.LastIndexOf('.') + 1)..];
        return (line.Offset + i + dot + 1, ownerPart.Length == 0 ? null : ownerPart, word[(dot + 1)..]);
    }

    private async Task<bool> EnsureLoadedAsync()
    {
        var key = CurrentKey();
        if (_objects is not null && !_stale && _loadedKey == key) return true;
        if (_tab.Running is not null || DateTime.UtcNow < _retryAfter) return _objects is not null && _loadedKey == key;
        if (_load is { IsCompleted: false }) await _load;
        else
        {
            _load = LoadAsync(key);
            await _load;
        }

        return _objects is not null && _loadedKey == key;
    }

    private async Task LoadAsync(string? key)
    {
        try
        {
            var list = new List<Obj>();
            if (_tab.Asa is { } asa)
            {
                await using var cmd = asa.CreateLookupCommand(AsaSql);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    list.Add(new Obj(r.GetString(0), r.GetString(1), r.GetString(2) switch { "BASE" => "table", "VIEW" => "view", _ => "procedure/function" }));
            }
            else if (_tab.Session is { } s)
            {
                await using var cmd = new Microsoft.Data.SqlClient.SqlCommand(SqlServerSql[0], s.UnderlyingConnection);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    list.Add(new Obj(r.GetString(0), r.GetString(1), r.GetString(2).Trim() switch { "U" => "table", "V" => "view", "P" or "PC" => "procedure", _ => "function" }));
            }

            _objects = list;
            _loadedKey = key;
            _stale = false;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            _retryAfter = DateTime.UtcNow.AddSeconds(30);
        }
    }
}
