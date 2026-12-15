using System.Data;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.AvalonEdit;
using SqlIsql.Connections;
using SqlIsql.Execution;
using SqlIsql.Transactions;

namespace SqlIsql.Desktop;

/// <summary>One query tab: SQL editor, results panel and (once connected) its own dedicated session.</summary>
public sealed class QueryTab : TabItem
{
    public TextEditor Editor { get; } = new()
    {
        FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        FontSize = 13,
        ShowLineNumbers = true,
        SyntaxHighlighting = ICSharpCode.AvalonEdit.Highlighting.HighlightingManager.Instance.GetDefinition("TSQL"),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    public TabControl ResultTabs { get; } = new();
    public CodeCompletion? Completion { get; set; }
    public ISqlSession? Session { get; set; }
    public SqlIsql.SqlAnywhere.AsaSession? Asa { get; set; }
    public Guid? ConnectionLogId { get; set; }
    public string? StorePid { get; set; }
    public string? StoreName { get; set; }

    /// <summary>Prominent text such as "PID 1234 - Store name", or null when not connected through a store.</summary>
    public string? PidLabel => StorePid is null ? null : $"PID {StorePid}" + (string.IsNullOrWhiteSpace(StoreName) ? "" : $" - {StoreName}");

    /// <summary>File the editor text was loaded from / last saved to; null for a scratch tab.</summary>
    public string? ScriptPath { get; set; }
    public bool ScriptModified { get; private set; }
    public event Action? ScriptModifiedChanged;
    private bool _loading;
    public string Label => ScriptPath is null ? $"Query {Number}" : System.IO.Path.GetFileName(ScriptPath);

    public void SetScript(string text, string? path)
    {
        _loading = true;
        Editor.Text = text;
        _loading = false;
        ScriptPath = path;
        ScriptModified = false;
    }

    public void MarkSaved(string path)
    {
        ScriptPath = path;
        ScriptModified = false;
    }

    /// <summary>The result sets of the last execution, for export.</summary>
    public IReadOnlyList<ResultSetData> LastResultSets { get; private set; } = [];

    /// <summary>The result set shown in the selected result tab, or null (for example when Messages is selected).</summary>
    public ResultSetData? SelectedResultSet =>
        ResultTabs.SelectedIndex is >= 0 and var i && i < LastResultSets.Count ? LastResultSets[i] : null;
    public CancellationTokenSource? Running { get; set; }
    private readonly TextBlock _title = new();

    /// <summary>Raised on Ctrl+mouse wheel: (true = editor / false = results, wheel delta).</summary>
    public event Action<bool, int>? ZoomRequested;

    public void ApplyFonts(UserSettings s)
    {
        Editor.FontFamily = new System.Windows.Media.FontFamily(s.EditorFontFamily);
        Editor.FontSize = UserSettings.ClampFontSize(s.EditorFontSize);
        ResultTabs.FontFamily = new System.Windows.Media.FontFamily(s.ResultFontFamily);
        ResultTabs.FontSize = UserSettings.ClampFontSize(s.ResultFontSize);
    }

    public QueryTab(int number)
    {
        Number = number;
        Editor.TextChanged += (_, _) =>
        {
            if (_loading || ScriptModified) return;
            ScriptModified = true;
            ScriptModifiedChanged?.Invoke();
        };
        Editor.PreviewMouseWheel += (_, e) => OnWheel(true, e);
        ResultTabs.PreviewMouseWheel += (_, e) => OnWheel(false, e);
        var split = new Grid();
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        split.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var splitter = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetRow(Editor, 0);
        Grid.SetRow(splitter, 1);
        Grid.SetRow(ResultTabs, 2);
        split.Children.Add(Editor);
        split.Children.Add(splitter);
        split.Children.Add(ResultTabs);
        Content = split;
        Header = _title;
        UpdateHeader(null);
    }

    private static bool IsInGrid(DependencyObject? d)
    {
        for (; d is not null; d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is DataGrid) return true;
        return false;
    }

    private void OnWheel(bool editor, System.Windows.Input.MouseWheelEventArgs e)
    {
        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == 0) return;
        // Over a result grid, Ctrl+wheel scrolls horizontally (handled by the grid) instead of zooming.
        if (!editor && IsInGrid(e.OriginalSource as DependencyObject)) return;
        e.Handled = true;
        ZoomRequested?.Invoke(editor, e.Delta);
    }

    public int Number { get; }

    private readonly List<IGridEditView> _views = [];

    public bool HasUnsavedGridEdits => _views.Any(v => v.HasUnsavedEdits);
    public int UnsavedGridEditCount => _views.Sum(v => v.UnsavedEditCount);

    /// <summary>Unapplied grid edits of this tab, for the close guard.</summary>
    public IUnsavedEditsSource? GridEdits => Session is null ? null : new TabEdits(this);

    public void DiscardGridEdits()
    {
        foreach (var v in _views) v.Discard();
    }

    private sealed class TabEdits(QueryTab tab) : IUnsavedEditsSource
    {
        public SessionId SessionId => tab.Session!.Id;
        public bool HasUnsavedEdits => tab.HasUnsavedGridEdits;
        public int UnsavedEditCount => tab.UnsavedGridEditCount;

        public async Task ApplyAsync(CancellationToken cancellationToken = default)
        {
            foreach (var v in tab._views.OfType<EditableResultView>().Where(v => v.HasUnsavedEdits))
            {
                var r = await v.ApplyCoreAsync();
                if (r is { Succeeded: false }) throw new InvalidOperationException(r.Message ?? "Grid edits could not be applied.");
            }
        }

        public void Discard() => tab.DiscardGridEdits();
    }

    public void UpdateHeader(SessionTransactionState? tx)
    {
        var db = Asa is not null ? $"ASA: {Asa.Info.DisplayName}" : Session is null ? "not connected" : Session.CurrentDatabase ?? Session.Profile.Server;
        var pending = tx?.IsPending == true || Asa?.HasPendingChanges == true ? " *" : "";
        _title.Text = $"{(ScriptModified && ScriptPath is not null ? "● " : "")}{Label} [{db}]{pending}";
    }

    public void ShowResult(ExecutionResult result, GridContext? editing = null, AsaGridContext? asaEditing = null)
    {
        ResultTabs.Items.Clear();
        _views.Clear();
        LastResultSets = result.ResultSets.ToList();
        foreach (var rs in result.ResultSets)
        {
            if (asaEditing is not null)
            {
                var view = new AsaEditableView(rs, asaEditing);
                _views.Add(view);
                ResultTabs.Items.Add(new TabItem { Header = $"Result {rs.Index + 1} ({rs.Rows.RowCount} rows{(rs.IsTruncated ? ", truncated" : "")})", Content = view });
                continue;
            }
            if (editing is not null)
            {
                var view = new EditableResultView(rs, editing);
                _views.Add(view);
                ResultTabs.Items.Add(new TabItem { Header = $"Result {rs.Index + 1} ({rs.Rows.RowCount} rows{(rs.IsTruncated ? ", truncated" : "")})", Content = view });
                continue;
            }
            var table = new DataTable();
            foreach (var c in rs.Columns) table.Columns.Add(Unique(table, c.Name), typeof(string));
            for (var r = 0; r < rs.Rows.RowCount; r++)
            {
                var row = table.NewRow();
                for (var c = 0; c < rs.Columns.Count; c++)
                    row[c] = Format(rs.Rows.GetValue(r, c));
                table.Rows.Add(row);
            }

            var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = true, SelectionUnit = DataGridSelectionUnit.CellOrRowHeader, SelectionMode = DataGridSelectionMode.Extended };
            grid.AutoGeneratingColumn += (_, e) => GridHelper.StyleNullCells(e.Column);
            grid.ItemsSource = table.DefaultView;
            GridHelper.AttachRowNumbers(grid);
            GridHelper.AttachReadOnlyMenu(grid, ScriptContext.For(ScriptContext.GuessTable(rs), rs, table.Columns.Cast<DataColumn>().Select(c => c.ColumnName).ToList(), []));
            GridHelper.AttachCopyKey(grid);
            GridHelper.SetColumnTypes(grid, rs.Columns.Select((c, i) => (table.Columns[i].ColumnName, c.SqlTypeName)));
            var header = $"Result {rs.Index + 1} ({rs.Rows.RowCount} rows{(rs.IsTruncated ? ", truncated" : "")})";
            ResultTabs.Items.Add(new TabItem { Header = header, Content = grid });
        }

        var messages = new TextBox { IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var lines = result.Messages.Select(m => m.Severity == MessageSeverity.Error && m.ErrorClass is not null
            ? $"Msg {m.ErrorNumber}, Level {m.ErrorClass}, State {m.ErrorState}, Line {m.LineNumber}: {m.Text}"
            : m.Text).ToList();
        lines.Add($"Completed in {result.Statistics.TotalDuration.TotalMilliseconds:N0} ms{(result.WasCancelled ? " (cancelled)" : "")}");
        messages.Text = string.Join(Environment.NewLine, lines);
        ResultTabs.Items.Add(new TabItem { Header = "Messages", Content = messages });
        ResultTabs.SelectedIndex = result.ResultSets.Count > 0 && !result.Messages.Any(m => m.Severity == MessageSeverity.Error) ? 0 : ResultTabs.Items.Count - 1;
    }

    private static string Unique(DataTable t, string name)
    {
        var n = string.IsNullOrEmpty(name) ? "(no name)" : name;
        var candidate = n;
        for (var i = 2; t.Columns.Contains(candidate); i++) candidate = $"{n}_{i}";
        return candidate;
    }

    /// <summary>Text shown for a database NULL. An empty string stays blank and the text NULL stays NULL, so the three are distinguishable.</summary>
    public const string NullText = "(Null)";

    internal static string Format(object? v) => v switch
    {
        null or DBNull => NullText,
        bool flag => flag ? "1" : "0",
        byte[] b => "0x" + Convert.ToHexString(b),
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.fff"),
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => v.ToString() ?? ""
    };

    public (string Sql, ExecutionScope Scope)? LastRun { get; set; }

    public void ApplyAutoRowHeight()
    {
        foreach (var item in ResultTabs.Items.OfType<TabItem>()) GridHelper.ApplyAutoHeight(item.Content);
    }

    public (string Sql, ExecutionScope Scope) GetSql(bool selectedOnly) =>
        selectedOnly ? (Editor.SelectedText, ExecutionScope.SelectedText) : (Editor.Text, ExecutionScope.AllText);
}
