using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SqlIsql.Execution;
using SqlIsql.SqlAnywhere;

namespace SqlIsql.Desktop;

/// <summary>Common surface of the editable result views, used by the tab for unsaved-edit prompts.</summary>
public interface IGridEditView
{
    bool HasUnsavedEdits { get; }
    int UnsavedEditCount { get; }
    void Discard();
}

public sealed record AsaGridContext(AsaSession Session, Func<Task> OnApplied, Func<bool> IsBusy, Action<string> Report, Window Owner, Action<string, long, long>? RecordHistory = null);

/// <summary>
/// Editable result grid for SQL Anywhere / ASA tabs. Edits are staged in the grid (pending), sent with "Apply to Database"
/// inside the tab's open transaction (executed but uncommitted), and made permanent only by the Commit button.
/// Only a plain single-table SELECT whose table has a primary key is editable; everything else is read-only.
/// </summary>
public sealed class AsaEditableView : Grid, IGridEditView
{
    private const string StateCol = "__state";

    private readonly ResultSetData _rs;
    private readonly AsaGridContext _ctx;
    private readonly DataTable _table = new();
    private readonly DataGrid _grid;
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _insert = new() { Content = "Insert Row", IsEnabled = false };
    private readonly Button _delete = new() { Content = "Delete Row(s)", IsEnabled = false };
    private readonly Button _apply = new() { Content = "Apply to Database", IsEnabled = false };
    private readonly Button _showSql = new() { Content = "Show SQL", IsEnabled = false, ToolTip = "Show the DML that Apply to Database would run (nothing is executed)" };
    private readonly Button _revert = new() { Content = "Revert All", IsEnabled = false };
    private readonly string[] _names;
    private readonly Dictionary<DataRow, string?[]> _orig = new();
    private readonly HashSet<DataRow> _new = [];
    private readonly HashSet<DataRow> _deleted = [];
    private readonly HashSet<DataRow> _applied = [];
    private readonly HashSet<DataRow> _locked = [];
    private AsaTableInfo? _info;
    private string _readOnlyReason = "Checking whether this result can be edited...";
    private bool _editable;
    private bool _syncing;
    private int? _ctxColumn;

    internal Task Ready { get; }
    internal string StatusText => _status.Text;
    internal DataTable Table => _table;
    internal bool IsEditable => _editable;

    public bool HasUnsavedEdits => UnsavedEditCount > 0;
    public int UnsavedEditCount => _new.Count(r => !_applied.Contains(r)) + _deleted.Count + _orig.Count(kv => !_new.Contains(kv.Key) && !_deleted.Contains(kv.Key) && IsModified(kv.Key));

    public AsaEditableView(ResultSetData rs, AsaGridContext ctx)
    {
        _rs = rs;
        _ctx = ctx;
        _names = new string[rs.Columns.Count];
        _table.Columns.Add(StateCol, typeof(string));
        _table.Columns.Add(GridHelper.ModCol, typeof(string));
        for (var c = 0; c < rs.Columns.Count; c++)
        {
            var n = string.IsNullOrEmpty(rs.Columns[c].Name) ? "(no name)" : rs.Columns[c].Name;
            if (n == StateCol) n += "_";
            var candidate = n;
            for (var i = 2; _table.Columns.Contains(candidate); i++) candidate = $"{n}_{i}";
            _names[c] = candidate;
            _table.Columns.Add(candidate, typeof(string));
        }

        GridHelper.AddNumericSortColumns(_table, rs.Columns.Select((c, i) => (_names[i], c.SqlTypeName)));

        _table.BeginLoadData();
        for (var r = 0; r < rs.Rows.RowCount; r++)
        {
            var row = _table.NewRow();
            row[StateCol] = "Clean";
            for (var c = 0; c < _names.Length; c++) row[_names[c]] = QueryTab.Format(rs.Rows.GetValue(r, c));
            _table.Rows.Add(row);
        }
        _table.EndLoadData();

        _grid = new DataGrid
        {
            AutoGenerateColumns = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            SelectionUnit = DataGridSelectionUnit.CellOrRowHeader,
            SelectionMode = DataGridSelectionMode.Extended,
            ItemsSource = _table.DefaultView,
            RowStyle = EditableResultView.BuildRowStyle()
        };
        _grid.AutoGeneratingColumn += (_, e) =>
        {
            if (e.PropertyName is StateCol or GridHelper.ModCol || GridHelper.IsSortShadow(e.PropertyName)) { e.Cancel = true; return; }
            e.Column.SortMemberPath = e.PropertyName;
            e.Column.Header = e.PropertyName.Replace("_", "__");
            e.Column.IsReadOnly = true;
            GridHelper.StyleNullCells(e.Column);
            GridHelper.StyleModifiedCells(e.Column, e.PropertyName);
        };
        _grid.BeginningEdit += OnBeginningEdit;
        _grid.CellEditEnding += OnCellEditEnding;
        _grid.PreviewMouseRightButtonDown += OnRightButtonDown;
        _grid.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; BuildMenu().IsOpen = true; };
        _grid.PreviewKeyDown += OnKeyDown;
        GridHelper.AttachRowNumbers(_grid);
        GridHelper.AttachCopyKey(_grid);
        GridHelper.SetColumnTypes(_grid, rs.Columns.Select((c, i) => (_names[i], c.SqlTypeName)));
        _grid.SelectionChanged += (_, _) => UpdateUi();
        _grid.SelectedCellsChanged += (_, _) => UpdateUi();

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { _insert, _delete, _apply, _showSql, _revert })
        {
            b.Padding = new Thickness(8, 2, 8, 2);
            b.Margin = new Thickness(2, 0, 2, 0);
            buttons.Children.Add(b);
        }
        DockPanel.SetDock(buttons, Dock.Left);
        bar.Children.Add(buttons);
        bar.Children.Add(_status);
        SetRow(bar, 0);
        SetRow(_grid, 1);
        Children.Add(bar);
        Children.Add(_grid);

        _insert.Click += async (_, _) => await Guard(() => { InsertRows(1); return Task.CompletedTask; });
        _delete.Click += async (_, _) => await Guard(() => { DeleteSelected(); return Task.CompletedTask; });
        _apply.Click += async (_, _) => await Guard(async () => { await ApplyCoreAsync(); });
        _revert.Click += (_, _) => Discard();
        _showSql.Click += (_, _) => ShowSql();

        UpdateUi();
        Ready = AnalyzeAsync();
    }

    private async Task AnalyzeAsync()
    {
        try
        {
            var table = AsaGridSql.TryGetSingleTable(_rs.SourceSql, out var why);
            if (table is null) { _readOnlyReason = why; return; }
            var info = await _ctx.Session.GetTableInfoAsync(table);
            var byName = info.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
            if (_rs.Columns.Any(c => !byName.ContainsKey(c.Name))) { _readOnlyReason = "a result column is not a plain column of the table"; return; }
            if (_rs.Columns.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _rs.Columns.Count) { _readOnlyReason = "duplicate column names"; return; }
            var keys = info.Columns.Where(c => c.IsKey).ToList();
            if (keys.Count == 0) { _readOnlyReason = $"{table.Table} has no primary key that the driver reports, so rows cannot be identified safely"; return; }
            if (keys.Any(k => !_rs.Columns.Any(c => c.Name.Equals(k.Name, StringComparison.OrdinalIgnoreCase)))) { _readOnlyReason = "the result does not include all primary key columns"; return; }
            _info = info;
            _editable = true;
            foreach (var col in _grid.Columns)
                col.IsReadOnly = !(Info(col.SortMemberPath) is { IsReadOnly: false, IsAutoIncrement: false });
        }
        catch (Exception ex)
        {
            _readOnlyReason = "the table could not be analysed: " + ex.Message;
        }
        finally
        {
            UpdateUi();
        }
    }

    private AsaColumnInfo? Info(string? gridName)
    {
        if (_info is null || gridName is null) return null;
        var ord = Array.IndexOf(_names, gridName);
        return ord < 0 ? null : _info.Columns.FirstOrDefault(c => c.Name.Equals(_rs.Columns[ord].Name, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsKeyColumn(string? gridName) => Info(gridName)?.IsKey == true;

    // ---- state ------------------------------------------------------------------------

    private static string? Text(DataRow row, string col) => row[col] as string;

    private bool IsModified(DataRow row) =>
        _orig.TryGetValue(row, out var o) && _names.Where((n, i) => Text(row, n) != o[i]).Any();

    private void Refresh(DataRow row)
    {
        _syncing = true;
        try
        {
            row[StateCol] = _deleted.Contains(row) ? "PendingDelete"
                : _new.Contains(row) ? (_applied.Contains(row) ? "Applied" : "New")
                : IsModified(row) ? "Modified"
                : _applied.Contains(row) ? "Applied" : "Clean";
            row[GridHelper.ModCol] = !_new.Contains(row) && !_deleted.Contains(row) && _orig.TryGetValue(row, out var o)
                ? GridHelper.ModList(_names.Where((n, i) => Text(row, n) != o[i]))
                : "";
        }
        finally { _syncing = false; }
        UpdateUi();
    }

    private void Snapshot(DataRow row)
    {
        if (!_orig.ContainsKey(row)) _orig[row] = _names.Select(n => Text(row, n)).ToArray();
    }

    private DataRow[] SelectedRows() =>
        GridHelper.SelectedRowViews(_grid).Select(v => v.Row).ToArray();

    private void UpdateUi()
    {
        _insert.IsEnabled = _editable;
        _delete.IsEnabled = _editable && SelectedRows().Length > 0;
        _apply.IsEnabled = _editable && HasUnsavedEdits;
        _showSql.IsEnabled = _editable && HasUnsavedEdits;
        _revert.IsEnabled = _editable && HasUnsavedEdits;
        if (!_editable) { _status.Text = "Read-only: " + _readOnlyReason; return; }
        var modified = _orig.Count(kv => !_new.Contains(kv.Key) && !_deleted.Contains(kv.Key) && IsModified(kv.Key));
        _status.Text = HasUnsavedEdits
            ? $"Editing {_info!.Table.Quoted}: {modified} modified, {_new.Count(r => !_applied.Contains(r))} new, {_deleted.Count} to delete - pending in the grid; click 'Apply to Database', then Commit."
            : $"Editable: {_info!.Table.Quoted} (key: {string.Join(", ", _info.Columns.Where(c => c.IsKey).Select(c => c.Name))}). Double-click a cell to edit; right-click for more.";
    }

    // ---- editing ----------------------------------------------------------------------

    private void OnBeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        if (!_editable || e.Row.Item is not DataRowView v) { e.Cancel = true; return; }
        var row = v.Row;
        if (_deleted.Contains(row) || _locked.Contains(row) || (IsKeyColumn(e.Column.SortMemberPath) && !_new.Contains(row))) { e.Cancel = true; return; }
        if (!_new.Contains(row)) Snapshot(row);
    }

    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (_syncing || e.EditAction != DataGridEditAction.Commit || e.Row.Item is not DataRowView v) return;
        var row = v.Row;
        // The DataTable receives the typed text after this event; end the row edit so bindings refresh, then update the row colour.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            Refresh(row);
        }));
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _editable && Keyboard.FocusedElement is not TextBox && SelectedRows().Length > 0)
        {
            e.Handled = true;
            DeleteSelected();
        }
    }

    private void InsertRows(int count)
    {
        DataRow? last = null;
        for (var i = 0; i < count; i++)
        {
            var row = _table.NewRow();
            foreach (var n in _names) row[n] = "";
            row[StateCol] = "New";
            _table.Rows.Add(row);
            _new.Add(row);
            last = row;
        }

        UpdateUi();
        FocusRow(last);
    }

    private void FocusRow(DataRow? row)
    {
        var view = row is null ? null : _grid.Items.Cast<DataRowView>().FirstOrDefault(v => v.Row == row);
        if (view is null) return;
        GridHelper.SelectOnly(_grid, view);
    }

    private void DeleteSelected()
    {
        var rows = SelectedRows();
        if (rows.Length == 0) throw new InvalidOperationException("Select at least one row.");
        if (rows.Length > 10 && MessageBox.Show(_ctx.Owner, $"Mark {rows.Length} rows for deletion?", "Delete rows", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        foreach (var row in rows)
        {
            if (_locked.Contains(row)) continue;
            if (_new.Contains(row)) { RemoveRow(row); continue; }
            Snapshot(row);
            _deleted.Add(row);
            Refresh(row);
        }
        UpdateUi();
    }

    private void RemoveRow(DataRow row)
    {
        _new.Remove(row); _deleted.Remove(row); _applied.Remove(row); _locked.Remove(row); _orig.Remove(row);
        _table.Rows.Remove(row);
    }

    private void Revert(IEnumerable<DataRow> rows)
    {
        foreach (var row in rows.ToList())
        {
            if (_new.Contains(row) && !_applied.Contains(row)) { RemoveRow(row); continue; }
            _deleted.Remove(row);
            if (_orig.TryGetValue(row, out var o))
            {
                _syncing = true;
                try { for (var i = 0; i < _names.Length; i++) row[_names[i]] = o[i]; }
                finally { _syncing = false; }
                _orig.Remove(row);
            }
            Refresh(row);
        }
        UpdateUi();
    }

    public void Discard() => Revert(_new.Concat(_deleted).Concat(_orig.Keys).Distinct().ToList());

    private void SetCell(DataRow row, int ordinal, string text)
    {
        if (!_new.Contains(row)) Snapshot(row);
        _syncing = true;
        try { row[_names[ordinal]] = text; } finally { _syncing = false; }
        Refresh(row);
    }

    private void UpdateSelected()
    {
        var rows = SelectedRows().Where(r => !_locked.Contains(r) && !_deleted.Contains(r)).ToArray();
        if (rows.Length == 0) throw new InvalidOperationException("Select at least one editable row.");
        var editable = Enumerable.Range(0, _names.Length).Where(i => Info(_names[i]) is { IsReadOnly: false, IsAutoIncrement: false, IsKey: false }).ToList();
        if (editable.Count == 0) throw new InvalidOperationException("There are no editable non-key columns.");
        if (GridDialogs.AskBulkUpdate(_ctx.Owner, rows.Length, _rs.Columns, editable) is not { } ask) return;
        var text = ask.Text ?? QueryTab.NullText;
        foreach (var row in rows) SetCell(row, ask.Column, text);
    }

    // ---- apply ------------------------------------------------------------------------

    private static object? Param(string? text, AsaColumnInfo info)
    {
        if (text is null || text == QueryTab.NullText) return null;
        if (text.Length == 0) return info.IsText ? "" : null;
        return text;
    }

    private (List<AsaGridStatement> Statements, List<DataRow> Rows) BuildStatements()
    {
        var keyCols = _info!.Columns.Where(c => c.IsKey).ToList();
        string Col(AsaColumnInfo c) => _names[_rs.Columns.First(rc => rc.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase)).Ordinal];
        var order = _table.Rows.Cast<DataRow>().ToList();
        var statements = new List<AsaGridStatement>();
        var rowsByTag = new List<DataRow>();

        IReadOnlyList<(string, object?)> KeyOf(DataRow row)
        {
            var o = _orig[row];
            return keyCols.Select(k => (k.Name, Param(o[Array.IndexOf(_names, Col(k))], k))).ToList();
        }

        foreach (var row in order.Where(r => !_new.Contains(r) && !_deleted.Contains(r) && IsModified(r)))
        {
            var o = _orig[row];
            var set = new List<(string, object?)>();
            for (var i = 0; i < _names.Length; i++)
                if (Text(row, _names[i]) != o[i] && Info(_names[i]) is { } ci) set.Add((ci.Name, Param(Text(row, _names[i]), ci)));
            rowsByTag.Add(row);
            statements.Add(AsaGridSql.BuildUpdate(_info.Table, set, KeyOf(row), rowsByTag.Count - 1));
        }

        foreach (var row in order.Where(r => _new.Contains(r) && !_applied.Contains(r) && !_deleted.Contains(r)))
        {
            var values = new List<(string, object?)>();
            for (var i = 0; i < _names.Length; i++)
            {
                var text = Text(row, _names[i]);
                if (string.IsNullOrEmpty(text)) continue;
                if (Info(_names[i]) is { } ci) values.Add((ci.Name, Param(text, ci)));
            }
            rowsByTag.Add(row);
            statements.Add(AsaGridSql.BuildInsert(_info.Table, values, rowsByTag.Count - 1));
        }

        foreach (var row in order.Where(r => _deleted.Contains(r)))
        {
            rowsByTag.Add(row);
            statements.Add(AsaGridSql.BuildDelete(_info.Table, KeyOf(row), rowsByTag.Count - 1));
        }

        return (statements, rowsByTag);
    }

    private void ShowSql() =>
        SqlPreviewWindow.Show(_ctx.Owner, SqlPreviewWindow.ForAsa(_editable && _info is not null && HasUnsavedEdits ? BuildStatements().Statements : []));

    public async Task<AsaApplyReport?> ApplyCoreAsync()
    {
        if (!_editable || _info is null || !HasUnsavedEdits) return null;
        if (_ctx.IsBusy()) throw new InvalidOperationException("A query is still running on this tab.");
        var (statements, rowsByTag) = BuildStatements();

        var script = _ctx.RecordHistory is null ? "" : SqlPreviewWindow.ForAsa(statements);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var report = await _ctx.Session.ApplyGridAsync(statements);
        timer.Stop();
        if (report.Succeeded)
        {
            _ctx.RecordHistory?.Invoke(script, timer.ElapsedMilliseconds, report.AppliedCount);
            foreach (var row in rowsByTag)
            {
                if (_deleted.Contains(row)) { RemoveRow(row); continue; }
                if (_new.Contains(row)) { _applied.Add(row); _locked.Add(row); }
                else { _applied.Add(row); _orig.Remove(row); }
                Refresh(row);
            }
            await _ctx.OnApplied();
            _ctx.Report($"{report.AppliedCount} grid change(s) applied to the database - NOT committed. Use Commit or Rollback.");
        }
        else
        {
            await _ctx.OnApplied();
            var rowNo = report.FailedTag is { } t && t < rowsByTag.Count ? _table.Rows.IndexOf(rowsByTag[t]) + 1 : 0;
            MessageBox.Show(_ctx.Owner, $"{report.Message}{(rowNo > 0 ? Environment.NewLine + "Failed at grid row " + rowNo + "." : "")}"
                + (report.RolledBack ? Environment.NewLine + "None of this batch was applied; your edits are still pending in the grid."
                                       : Environment.NewLine + "The batch could not be undone automatically; earlier statements of this batch may still be in your transaction. Use Rollback if unsure."),
                "Apply failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        return report;
    }

    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { MessageBox.Show(_ctx.Owner, ex.Message, "Grid", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // ---- context menu -----------------------------------------------------------------

    private void OnRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _ctxColumn = null;
        if (e.OriginalSource is not DependencyObject src) return;
        var cell = FindAncestor<DataGridCell>(src);
        GridHelper.SelectAt(_grid, src);
        if (cell is not null) _ctxColumn = Array.IndexOf(_names, cell.Column.SortMemberPath);
        if (_ctxColumn < 0) _ctxColumn = null;
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _grid };
        var rows = SelectedRows();
        var some = _editable && rows.Length > 0;

        MenuItem Item(string header, bool enabled, Action run, string? tip = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, ToolTip = enabled ? null : tip ?? (_editable ? null : "Read-only: " + _readOnlyReason) };
            mi.Click += async (_, _) => await Guard(() => { run(); return Task.CompletedTask; });
            return mi;
        }

        menu.Items.Add(Item("Insert Row", _editable, () => InsertRows(1)));
        menu.Items.Add(Item("Insert Multiple Rows...", _editable, () =>
        {
            if (GridDialogs.AskCount(_ctx.Owner, "Insert multiple rows", "How many blank rows to add (1-100)?", 100) is { } n) InsertRows(n);
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Update Selected Rows...", some, UpdateSelected, "Select one or more rows first."));
        menu.Items.Add(Item("Delete Row(s)", some, DeleteSelected, "Select one or more rows first."));
        menu.Items.Add(new Separator());
        menu.Items.Add(GridHelper.CopyCellsItem(_grid));
        menu.Items.Add(Item("Copy Rows", rows.Length > 0, () =>
        {
            var lines = new List<string> { string.Join(',', _rs.Columns.Select(c => c.Name)) };
            lines.AddRange(rows.Select(r => string.Join(',', _names.Select((n, i) => GridHelper.Literal(Text(r, n), _rs.Columns[i].SqlTypeName)))));
            try { Clipboard.SetText(string.Join(Environment.NewLine, lines)); } catch (System.Runtime.InteropServices.ExternalException) { }
        }, "Select one or more rows first."));
        menu.Items.Add(Item("Duplicate Row", some && rows.All(r => !_locked.Contains(r)), () =>
        {
            DataRow? last = null;
            foreach (var src in rows)
            {
                var row = _table.NewRow();
                for (var i = 0; i < _names.Length; i++)
                    row[_names[i]] = Info(_names[i]) is { IsAutoIncrement: true } || IsKeyColumn(_names[i]) ? "" : Text(src, _names[i]);
                row[StateCol] = "New";
                _table.Rows.Add(row);
                _new.Add(row);
                last = row;
            }
            UpdateUi();
            FocusRow(last);
        }, "Select a row first. Key and identity columns are left blank in the copy."));
        menu.Items.Add(ScriptGenerator.Menu(_grid, ScriptContext.For(
            _info?.Table.Quoted ?? ScriptContext.GuessTable(_rs), _rs, _names,
            _info?.Columns.Where(c => c.IsKey).Select(c => c.Name).ToList() ?? [])));
        menu.Items.Add(Item("Set Cell to NULL", some && _ctxColumn is { } c && Info(_names[c]) is { IsReadOnly: false, IsAutoIncrement: false, AllowNull: true, IsKey: false }, () =>
        {
            foreach (var r in rows.Where(r => !_locked.Contains(r) && !_deleted.Contains(r))) SetCell(r, _ctxColumn!.Value, QueryTab.NullText);
        }, "Right-click a nullable, non-key cell."));
        menu.Items.Add(Item("Revert Changes", some, () => Revert(rows), "Select one or more rows first."));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Apply Changes to Database", _editable && HasUnsavedEdits, () => _ = Guard(async () => { await ApplyCoreAsync(); }), "There are no pending changes."));
        menu.Items.Add(Item("Revert All Pending Changes", _editable && HasUnsavedEdits, Discard, "There are no pending changes."));
        return menu;
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return default;
    }
}
