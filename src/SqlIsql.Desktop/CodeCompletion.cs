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

    private sealed class Item(string name, string insert, string description, Action? completed = null) : ICompletionData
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
            if (completed is not null) textArea.Dispatcher.BeginInvoke(completed, System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    private sealed record Param(string Text, bool IsOutput);

    private readonly Dictionary<string, List<Param>> _paramCache = new(StringComparer.OrdinalIgnoreCase);
    private InsightWindow? _insight;

    private static bool IsRoutine(Obj o) => o.Kind is "procedure" or "function" or "procedure/function";

    [GeneratedRegex(@"(?<name>(?:[\[""]?[A-Za-z_][\w@#$ ]*[\]""]?\s*\.\s*)?[\[""]?[A-Za-z_][\w@#$]*[\]""]?)\s*\($")]
    private static partial Regex CallBeforeParenRegex();

    private static string SqlLiteral(string s) => "'" + s.Replace("'", "''") + "'";

    private async Task<List<Param>?> LoadParamsAsync(Obj o)
    {
        var key = o.Schema + "." + o.Name;
        if (_paramCache.TryGetValue(key, out var cached)) return cached;
        if (_tab.Running is not null) return null;
        var list = new List<Param>();
        try
        {
            if (_tab.Asa is { } asa)
            {
                var sql = "SELECT pp.parm_name, d.domain_name, pp.width, pp.parm_mode_in, pp.parm_mode_out FROM SYS.SYSPROCPARM pp " +
                          "JOIN SYS.SYSPROCEDURE p ON p.proc_id = pp.proc_id JOIN SYS.SYSUSER u ON u.user_id = p.creator " +
                          "JOIN SYS.SYSDOMAIN d ON d.domain_id = pp.domain_id " +
                          $"WHERE p.proc_name = {SqlLiteral(o.Name)} AND u.user_name = {SqlLiteral(o.Schema)} AND pp.parm_type = 0 ORDER BY pp.parm_id";
                await using var cmd = asa.CreateLookupCommand(sql);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var type = r.GetString(1);
                    var width = r.IsDBNull(2) ? 0 : Convert.ToInt32(r.GetValue(2));
                    var isIn = !r.IsDBNull(3) && Convert.ToString(r.GetValue(3)) is "Y" or "1" or "True";
                    var isOut = !r.IsDBNull(4) && Convert.ToString(r.GetValue(4)) is "Y" or "1" or "True";
                    var mode = isIn && isOut ? "INOUT " : isOut ? "OUT " : "IN ";
                    var typeText = type.Contains("char", StringComparison.OrdinalIgnoreCase) && width > 0 ? $"{type}({width})" : type;
                    list.Add(new Param($"{mode}{r.GetString(0)} {typeText}", isOut));
                }
            }
            else if (_tab.Session is { } s)
            {
                const string sql = "SELECT p.name, t.name, p.max_length, p.precision, p.scale, p.is_output, p.has_default_value " +
                                   "FROM sys.parameters p JOIN sys.types t ON t.user_type_id = p.user_type_id " +
                                   "WHERE p.object_id = OBJECT_ID(@n) AND p.parameter_id > 0 ORDER BY p.parameter_id";
                await using var cmd = new Microsoft.Data.SqlClient.SqlCommand(sql, s.UnderlyingConnection);
                cmd.Parameters.AddWithValue("@n", $"[{o.Schema.Replace("]", "]]")}].[{o.Name.Replace("]", "]]")}]");
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var type = r.GetString(1);
                    int len = Convert.ToInt32(r.GetValue(2));
                    var typeText = type.ToLowerInvariant() switch
                    {
                        "varchar" or "char" or "varbinary" or "binary" => $"{type}({(len == -1 ? "max" : len)})",
                        "nvarchar" or "nchar" => $"{type}({(len == -1 ? "max" : len / 2)})",
                        "decimal" or "numeric" => $"{type}({r.GetByte(3)},{r.GetByte(4)})",
                        _ => type
                    };
                    var output = r.GetBoolean(5);
                    list.Add(new Param($"{r.GetString(0)} {typeText}{(output ? " OUTPUT" : "")}{(r.GetBoolean(6) ? " = default" : "")}", output));
                }
            }
            else return null;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            return null;
        }

        _paramCache[key] = list;
        return list;
    }

    /// <summary>Shows the routine's parameter list in a small tip next to the caret, highlighting the parameter being typed.</summary>
    private async Task ShowParametersAsync(Obj o)
    {
        if (!_enabled() || !IsRoutine(o)) return;
        var ps = await LoadParamsAsync(o);
        if (ps is null) return;
        _insight?.Close();

        var area = _tab.Editor.TextArea;
        var start = area.Caret.Offset;
        var tip = new System.Windows.Controls.TextBlock { Margin = new System.Windows.Thickness(4, 2, 4, 2), FontFamily = new FontFamily("Consolas") };
        void Render()
        {
            var text = _tab.Editor.Document.GetText(Math.Min(start, area.Caret.Offset), Math.Abs(area.Caret.Offset - start));
            var index = Math.Max(0, area.Caret.Offset >= start ? text.Count(ch => ch == ',') : 0);
            tip.Inlines.Clear();
            var highlight = System.Windows.Application.Current?.TryFindResource(EditColors.ParameterKey) as Brush ?? Brushes.Red;
            tip.Inlines.Add(new System.Windows.Documents.Run(o.Name + (ps.Count == 0 ? "  (no parameters)" : "(")));
            for (var i = 0; i < ps.Count; i++)
            {
                tip.Inlines.Add(new System.Windows.Documents.LineBreak());
                var run = new System.Windows.Documents.Run("    " + ps[i].Text + (i < ps.Count - 1 ? "," : ""));
                if (i == index) { run.FontWeight = System.Windows.FontWeights.Bold; run.Foreground = highlight; }
                tip.Inlines.Add(run);
            }

            if (ps.Count > 0)
            {
                tip.Inlines.Add(new System.Windows.Documents.LineBreak());
                tip.Inlines.Add(new System.Windows.Documents.Run(")"));
            }
        }

        Render();
        var window = new InsightWindow(area) { Content = tip, StartOffset = start, EndOffset = _tab.Editor.Document.TextLength + 100000, CloseAutomatically = true };
        EventHandler caretMoved = (_, _) => Render();
        area.Caret.PositionChanged += caretMoved;
        TextCompositionEventHandler typed = (_, e) => { if (e.Text == ")") window.Close(); };
        area.TextEntered += typed;
        window.Closed += (_, _) =>
        {
            area.Caret.PositionChanged -= caretMoved;
            area.TextEntered -= typed;
            if (_insight == window) _insight = null;
        };
        _insight = window;
        window.Show();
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
        else if (c == '(') _ = ShowParametersForCallAsync();
    }

    /// <summary>When the user types "(" right after a known procedure or function name, shows its parameters.</summary>
    private async Task ShowParametersForCallAsync()
    {
        if (!_enabled() || _objects is null || _loadedKey != CurrentKey()) return;
        var editor = _tab.Editor;
        var line = editor.Document.GetLineByOffset(editor.CaretOffset);
        var before = editor.Document.GetText(line.Offset, editor.CaretOffset - line.Offset);
        if (CallBeforeParenRegex().Match(before) is not { Success: true } m) return;
        var parts = m.Groups["name"].Value.Split('.').Select(p => p.Trim().Trim('[', ']', '"')).ToArray();
        var name = parts[^1];
        var schema = parts.Length > 1 ? parts[^2] : null;
        var found = _objects.FirstOrDefault(o => IsRoutine(o) && o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                                && (schema is null || o.Schema.Equals(schema, StringComparison.OrdinalIgnoreCase)));
        if (found is not null) await ShowParametersAsync(found);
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

    /// <summary>Opens the completion list for the word at the caret (the Edit menu's Open Text Completer).</summary>
    public void ShowManual() => _ = ShowAsync(manual: true);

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
            var obj = o;
            window.CompletionList.CompletionData.Add(new Item(o.Name, insert, $"{o.Schema}.{o.Name}  ({o.Kind})", IsRoutine(o) ? () => _ = ShowParametersAsync(obj) : null));
        }

        window.CompletionList.SelectItem(prefix);
        var longest = matches.Max(o => o.Name.Length);
        window.Width = Math.Clamp(longest * 8.5 + 50, 260, 640);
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
            _paramCache.Clear();
            _loadedKey = key;
            _stale = false;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            _retryAfter = DateTime.UtcNow.AddSeconds(30);
        }
    }
}
