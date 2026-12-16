using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SqlIsql.Connections;
using SqlIsql.Execution;
using SqlIsql.GridEngine;

namespace SqlIsql.Desktop;

/// <summary>What an editable result view needs from the hosting window/tab.</summary>
public sealed record GridContext(
    ISqlSession Session,
    Func<GridEditService> CreateService,
    Func<Task> OnApplied,
    Func<bool> IsBusy,
    Action<string> Report,
    Window Owner,
    Action<string, long, long>? RecordHistory = null);

/// <summary>
/// A result set that can be edited in place (when the grid engine proves it safe). Edits are staged in the UI
/// (pending), sent to the database on the tab's own connection with "Apply to Database" (executed but uncommitted),
/// and become permanent only after the user commits the transaction.
/// </summary>
public sealed class EditableResultView : Grid, IGridEditView
{
    private const string KeyCol = "__key";
    private const string StateCol = "__state";

    private readonly ResultSetData _rs;
    private readonly GridContext _ctx;
    private readonly GridEditService _svc;
    private readonly DataTable _table = new();
    private readonly DataGrid _grid;
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _insert = new() { Content = "Insert Row", IsEnabled = false };
    private readonly Button _delete = new() { Content = "Delete Row(s)", IsEnabled = false };
    private readonly Button _apply = new() { Content = "Apply to Database", IsEnabled = false };
    private readonly Button _showSql = new() { Content = "Show SQL", IsEnabled = false, ToolTip = "Show the DML that Apply to Database would run (nothing is executed)" };
    private readonly Button _revert = new() { Content = "Revert All", IsEnabled = false };
    private readonly string[] _names;
    private readonly Dictionary<string, int> _ordinalByName = new();
    private readonly Dictionary<int, DataRow> _rows = new();
    private readonly HashSet<int> _touched = [];
    private readonly HashSet<int> _deleteRequested = [];
    private readonly int _baseCount;
    private EditabilityResult? _edit;
    private GridContextMenuModel? _menu;
    private ChangeSet? _changes;
    private HashSet<int>? _editableColumns;
    private bool _syncing;
    private int? _ctxKey;
    private int? _ctxColumn;

    public bool HasUnsavedEdits => _changes?.HasUnsavedEdits ?? false;
    public int UnsavedEditCount => _changes is null ? 0 : _changes.Counts.Modified + _changes.Counts.New + _changes.Counts.PendingDelete;

    internal Task Ready { get; private set; } = Task.CompletedTask;
    internal string StatusText => _status.Text;
    internal ChangeSet? Changes => _changes;
    internal DataTable Table => _table;
    internal DataGrid Grid => _grid;
    internal Task InsertRowsForTestAsync(int count) => InsertRowsAsync(count);
    internal void CommitCellForTest(int key, int ordinal, string text) => CommitCell(key, ordinal, text);

    public EditableResultView(ResultSetData rs, GridContext ctx)
    {
        _rs = rs;
        _ctx = ctx;
        _svc = ctx.CreateService();
        _baseCount = rs.Rows.RowCount;
        _names = new string[rs.Columns.Count];

        _table.Columns.Add(KeyCol, typeof(int));
        _table.Columns.Add(StateCol, typeof(string));
        _table.Columns.Add(GridHelper.ModCol, typeof(string));
        for (var c = 0; c < rs.Columns.Count; c++)
        {
            _names[c] = Unique(rs.Columns[c].Name);
            _ordinalByName[_names[c]] = c;
            _table.Columns.Add(_names[c], typeof(string));
        }

        GridHelper.AddNumericSortColumns(_table, rs.Columns.Select((c, i) => (_names[i], c.SqlTypeName)));

        _table.BeginLoadData();
        for (var r = 0; r < _baseCount; r++)
        {
            var row = _table.NewRow();
            row[KeyCol] = r;
            row[StateCol] = "Clean";
            for (var c = 0; c < rs.Columns.Count; c++) row[_names[c]] = QueryTab.Format(rs.Rows.GetValue(r, c));
            _table.Rows.Add(row);
            _rows[r] = row;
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
            RowStyle = BuildRowStyle()
        };
        _grid.AutoGeneratingColumn += OnAutoGeneratingColumn;
        GridHelper.AttachRowNumbers(_grid);
        GridHelper.AttachCopyKey(_grid);
        GridHelper.SetColumnTypes(_grid, rs.Columns.Select((c, i) => (_names[i], c.SqlTypeName)));
        _grid.BeginningEdit += OnBeginningEdit;
        _grid.CellEditEnding += OnCellEditEnding;
        _grid.PreviewMouseRightButtonDown += OnRightButtonDown;
        _grid.PreviewMouseRightButtonUp += OnRightButtonUp;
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

        _insert.Click += async (_, _) => await Guard(() => InsertRowsAsync(1));
        _delete.Click += async (_, _) => await Guard(() => DeleteSelectedAsync());
        _apply.Click += async (_, _) => await Guard(async () => { await ApplyCoreAsync(); });
        _showSql.Click += (_, _) => SqlPreviewWindow.Show(_ctx.Owner, SqlPreviewWindow.ForSqlServer(HasUnsavedEdits ? _svc.PreviewStatements() : []));
        _revert.Click += async (_, _) => await Guard(() => { _changes?.RevertAll(); return Task.CompletedTask; });

        _status.Text = "Checking whether this result can be edited...";
        Ready = AnalyzeAsync();
    }

    private async Task AnalyzeAsync()
    {
        try
        {
            _edit = await _svc.PrepareAsync(_ctx.Session, _rs);
        }
        catch (Exception ex)
        {
            _edit = new EditabilityResult(EditabilityStatus.ReadOnly, ReadOnlyReason.AnalysisFailed, null, null, [], "The query could not be analysed: " + ex.Message);
        }

        _changes = _svc.Changes as ChangeSet;
        if (_changes is not null)
        {
            _menu = new GridContextMenuModel(_changes, _rs.Columns, text => { try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.ExternalException) { } });
            // The engine raises Changed from pool threads while applying; WPF objects must be touched on the UI thread.
            _changes.Changed += (_, _) => { if (Dispatcher.CheckAccess()) Sync(); else Dispatcher.Invoke(Sync); };
        }

        if (_edit.Status == EditabilityStatus.Editable)
        {
            _editableColumns = _edit.EditableColumnOrdinals.ToHashSet();
            foreach (var col in _grid.Columns) col.IsReadOnly = !(_ordinalByName.TryGetValue(col.SortMemberPath ?? "", out var o) && _editableColumns.Contains(o));
        }

        UpdateUi();
    }

    internal static Style BuildRowStyle()
    {
        var style = new Style(typeof(DataGridRow));
        void Add(string state, Color color)
        {
            var t = new DataTrigger { Binding = new System.Windows.Data.Binding("[" + StateCol + "]"), Value = state };
            t.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(color)));
            style.Triggers.Add(t);
        }
        void AddDynamic(string state, string key)
        {
            var t = new DataTrigger { Binding = new System.Windows.Data.Binding("[" + StateCol + "]"), Value = state };
            t.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension(key)));
            style.Triggers.Add(t);
        }
        AddDynamic("Modified", EditColors.ModifiedRowKey);
        AddDynamic("New", EditColors.NewRowKey);
        Add("PendingDelete", Color.FromRgb(250, 214, 214));
        Add("Applied", Color.FromRgb(214, 232, 250));
        Add("Conflict", Color.FromRgb(255, 214, 160));
        Add("Failed", Color.FromRgb(240, 150, 150));
        return style;
    }

    private void OnAutoGeneratingColumn(object? sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        if (e.PropertyName is KeyCol or StateCol or GridHelper.ModCol || GridHelper.IsSortShadow(e.PropertyName)) { e.Cancel = true; return; }
        e.Column.SortMemberPath = e.PropertyName;
        e.Column.Header = e.PropertyName.Replace("_", "__");
        e.Column.IsReadOnly = !(_editableColumns is not null && _ordinalByName.TryGetValue(e.PropertyName, out var o) && _editableColumns.Contains(o));
        GridHelper.StyleNullCells(e.Column);
        GridHelper.StyleModifiedCells(e.Column, e.PropertyName);
    }

    private void OnBeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Row.Item is not DataRowView drv) return;
        var state = (string)drv[StateCol];
        var isNew = (int)drv[KeyCol] >= _baseCount;
        if (state is "Applied" or "PendingDelete" || (isNew && state is "Conflict" or "Failed")) e.Cancel = true;
    }

    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (_syncing || e.EditAction != DataGridEditAction.Commit || e.Row.Item is not DataRowView drv) return;
        var name = e.Column.SortMemberPath;
        if (!_ordinalByName.TryGetValue(name, out var ordinal)) return;
        var key = (int)drv[KeyCol];
        var text = (e.EditingElement as TextBox)?.Text ?? "";
        // Let WPF finish the edit first, then replace the typed text by the engine's normalised value (or restore it on error).
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            CommitCell(key, ordinal, text);
        }));
    }

    private void CommitCell(int key, int ordinal, string text)
    {
        if (_changes is null) return;
        _touched.Add(key);
        if (text == CellText(key, ordinal)) { Sync(); return; }
        try
        {
            var value = ValueParser.Parse(_rs.Columns[ordinal], text);
            _changes.EditCell(key, ordinal, value);
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            Sync();
            MessageBox.Show(_ctx.Owner, ex.Message, "Invalid value", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private string CellText(int key, int ordinal)
    {
        if (_changes is null) return "";
        if (key >= _baseCount && !_changes.GetNewRowValues(key).ContainsKey(ordinal)) return "";
        return QueryTab.Format(_changes.GetValue(key, ordinal));
    }

    /// <summary>Brings the displayed rows in line with the change set (values, new rows, removed rows, row colours).</summary>
    private void Sync()
    {
        if (_changes is null) return;
        _syncing = true;
        try
        {
            var keys = new HashSet<int>(_touched);
            keys.UnionWith(_changes.PendingRowKeys);
            foreach (var key in keys.Order())
            {
                var state = _changes.GetRowState(key);
                var isNew = key >= _baseCount;
                if ((isNew && state == GridRowState.Clean) || (state == GridRowState.Applied && _deleteRequested.Contains(key)))
                {
                    if (_rows.Remove(key, out var gone)) _table.Rows.Remove(gone);
                    _touched.Remove(key);
                    continue;
                }

                if (!_rows.TryGetValue(key, out var row))
                {
                    row = _table.NewRow();
                    row[KeyCol] = key;
                    _table.Rows.Add(row);
                    _rows[key] = row;
                }

                for (var c = 0; c < _names.Length; c++)
                {
                    var text = CellText(key, c);
                    if (row[_names[c]] as string != text) row[_names[c]] = text;
                }

                row[StateCol] = state == GridRowState.Clean ? "Clean" : state.ToString();
                row[GridHelper.ModCol] = state == GridRowState.Modified
                    ? GridHelper.ModList(_changes.GetCellChanges(key).Select(ch => _names[ch.ColumnOrdinal]))
                    : "";
                if (state == GridRowState.PendingDelete) _deleteRequested.Add(key);
                else if (state != GridRowState.Applied) _deleteRequested.Remove(key);
                if (state == GridRowState.Clean) _touched.Remove(key); else _touched.Add(key);
            }
        }
        finally
        {
            _syncing = false;
        }

        UpdateUi();
    }

    private void UpdateUi()
    {
        var editable = _edit?.Status == EditabilityStatus.Editable && _changes is not null;
        _insert.IsEnabled = editable;
        _delete.IsEnabled = editable && GridHelper.SelectedRowViews(_grid).Count > 0;
        _apply.IsEnabled = editable && HasUnsavedEdits;
        _showSql.IsEnabled = editable && HasUnsavedEdits;
        _revert.IsEnabled = editable && HasUnsavedEdits;
        if (_edit is null) return;
        if (!editable)
        {
            _status.Text = "Read-only: " + (_edit.Explanation ?? _edit.Reason.ToString());
            return;
        }

        var c = _changes!.Counts;
        var t = _edit.Table!;
        _status.Text = HasUnsavedEdits
            ? $"Editing [{t.Schema}].[{t.Table}]: {c.Modified} modified, {c.New} new, {c.PendingDelete} to delete - pending in the grid; click 'Apply to Database', then Commit."
            : $"Editable: [{t.Schema}].[{t.Table}] (key: {string.Join(", ", _edit.Identity!.KeyColumns)}). Double-click a cell to edit; right-click for more.";
    }

    private async Task Guard(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            MessageBox.Show(_ctx.Owner, ex.Message, "Grid", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public async Task<ApplyResult?> ApplyCoreAsync()
    {
        if (_changes is null || !HasUnsavedEdits) return null;
        if (_ctx.IsBusy()) throw new InvalidOperationException("A query is still running on this tab.");
        var script = _ctx.RecordHistory is null ? "" : SqlPreviewWindow.ForSqlServer(_svc.PreviewStatements());
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var result = await _svc.ApplyAsync();
        timer.Stop();
        Sync();
        await _ctx.OnApplied();
        if (result.Succeeded)
        {
            var n = result.Outcomes.Count(o => o.ResultingState == GridRowState.Applied);
            _ctx.RecordHistory?.Invoke(script, timer.ElapsedMilliseconds, result.Outcomes.Sum(o => (long)o.AffectedRows));
            _ctx.Report($"{n} grid change(s) applied to the database - NOT committed. Use Commit or Rollback.");
        }
        else
        {
            var details = string.Join(Environment.NewLine, result.Outcomes.Where(o => o.ErrorMessage is not null).Select(o => $"Row {o.RowKey + 1}: {o.ErrorMessage}"));
            MessageBox.Show(_ctx.Owner, (result.Message ?? "The changes could not be applied.") + (details.Length > 0 ? Environment.NewLine + details : "")
                + (result.RolledBackToSavepoint ? Environment.NewLine + "None of this batch was applied; your edits are still pending in the grid." : ""),
                "Apply failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        return result;
    }

    public void Discard() => _changes?.RevertAll();

    // ---- selection and context menu -------------------------------------------------

    private List<int> SelectedKeys() => GridHelper.SelectedRowViews(_grid).Select(v => (int)v[KeyCol]).ToList();

    private void OnRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _ctxKey = null;
        _ctxColumn = null;
        if (e.OriginalSource is not DependencyObject src) return;
        var row = FindAncestor<DataGridRow>(src);
        var cell = FindAncestor<DataGridCell>(src);
        GridHelper.SelectAt(_grid, src);
        if (row?.Item is DataRowView drv)
        {
            _ctxKey = (int)drv[KeyCol];
            if (cell is not null && _ordinalByName.TryGetValue(cell.Column.SortMemberPath ?? "", out var o)) _ctxColumn = o;
        }
    }

    private void OnRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        BuildMenu().IsOpen = true;
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _grid };
        if (_menu is null || _edit is null || _changes is null)
        {
            menu.Items.Add(new MenuItem { Header = "Checking editability...", IsEnabled = false });
            return menu;
        }

        var snap = new SelectionSnapshot(SelectedKeys(), _ctxKey, _ctxColumn);
        var health = _ctx.Session.Health;
        var items = _menu.GetItems(snap, _edit, health is SessionHealth.Connected or SessionHealth.Busy);

        MenuItem Item(string header, GridMenuAction action, Func<Task> run)
        {
            var state = items.First(i => i.Action == action);
            var mi = new MenuItem { Header = header, IsEnabled = state.IsEnabled, ToolTip = state.DisabledReason };
            mi.Click += async (_, _) => await Guard(run);
            return mi;
        }

        var keys = snap.RowKeys;
        menu.Items.Add(Item("Insert Row", GridMenuAction.InsertRow, () => InsertRowsAsync(1)));
        menu.Items.Add(Item("Insert Multiple Rows...", GridMenuAction.InsertMultipleRows, () => InsertManyAsync()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Update Row (edit cell)", GridMenuAction.UpdateRow, () => BeginEdit(snap)));
        menu.Items.Add(Item("Update Selected Rows...", GridMenuAction.UpdateSelectedRows, () => BulkUpdateAsync(keys)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete Row", GridMenuAction.DeleteRow, () => DeleteAsync(snap, GridMenuAction.DeleteRow)));
        menu.Items.Add(Item("Delete Selected Rows", GridMenuAction.DeleteSelectedRows, () => DeleteAsync(snap, GridMenuAction.DeleteSelectedRows)));
        menu.Items.Add(new Separator());
        menu.Items.Add(GridHelper.CopyCellsItem(_grid));
        menu.Items.Add(Item("Copy Rows", GridMenuAction.CopyRows, () => RunMenuAsync(snap, GridMenuAction.CopyRows)));
        menu.Items.Add(Item("Duplicate Row", GridMenuAction.DuplicateRow, () => RunMenuAsync(snap, GridMenuAction.DuplicateRow, checkApplied: true)));
        menu.Items.Add(ScriptGenerator.Menu(_grid, BuildScriptContext()));
        menu.Items.Add(Item("Revert Changes", GridMenuAction.RevertChanges, () => RunMenuAsync(snap, GridMenuAction.RevertChanges)));
        menu.Items.Add(new Separator());

        var nullable = _ctxKey is not null && _ctxColumn is { } oc && _editableColumns?.Contains(oc) == true && _rs.Columns[oc].IsNullable;
        var setNull = new MenuItem { Header = "Set Cell to NULL", IsEnabled = nullable && _edit.Status == EditabilityStatus.Editable };
        setNull.Click += async (_, _) => await Guard(() =>
        {
            RejectApplied([_ctxKey!.Value]);
            _touched.Add(_ctxKey.Value);
            _changes.EditCell(_ctxKey.Value, _ctxColumn!.Value, null);
            return Task.CompletedTask;
        });
        menu.Items.Add(setNull);
        var apply = new MenuItem { Header = "Apply Changes to Database", IsEnabled = HasUnsavedEdits };
        apply.Click += async (_, _) => await Guard(async () => { await ApplyCoreAsync(); });
        menu.Items.Add(apply);
        var revertAll = new MenuItem { Header = "Revert All Pending Changes", IsEnabled = HasUnsavedEdits };
        revertAll.Click += (_, _) => _changes.RevertAll();
        menu.Items.Add(revertAll);
        return menu;
    }

    private ScriptContext? BuildScriptContext()
    {
        var t = _edit?.Table;
        var table = t is null ? ScriptContext.GuessTable(_rs)
            : (string.IsNullOrEmpty(t.Database) ? "" : "[" + t.Database.Replace("]", "]]") + "].") + "[" + t.Schema.Replace("]", "]]") + "].[" + t.Table.Replace("]", "]]") + "]";
        return ScriptContext.For(table, _rs, _names, _edit?.Identity?.KeyColumns ?? []);
    }

    private void RejectApplied(IEnumerable<int> keys)
    {
        if (keys.Any(k => k >= _baseCount && _changes!.GetRowState(k) == GridRowState.Applied))
            throw new InvalidOperationException("This inserted row was already applied. Re-run the query to refresh the grid before changing it again.");
    }

    private Task RunMenuAsync(SelectionSnapshot snap, GridMenuAction action, bool checkApplied = false)
    {
        if (checkApplied) RejectApplied(snap.RowKeys);
        _touched.UnionWith(snap.RowKeys);
        return _menu!.ExecuteAsync(action, snap);
    }

    private Task DeleteAsync(SelectionSnapshot snap, GridMenuAction action)
    {
        RejectApplied(snap.RowKeys);
        if (snap.RowKeys.Count > _svc.Options.ConfirmThreshold &&
            MessageBox.Show(_ctx.Owner, $"Mark {snap.RowKeys.Count} rows for deletion?", "Delete rows", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return Task.CompletedTask;
        return RunMenuAsync(snap, action);
    }

    private Task DeleteSelectedAsync()
    {
        var keys = SelectedKeys();
        if (keys.Count == 0) throw new InvalidOperationException("Select at least one row.");
        var snap = new SelectionSnapshot(keys, null, null);
        _menu!.GetItems(snap, _edit!, true);
        return DeleteAsync(snap, keys.Count == 1 ? GridMenuAction.DeleteRow : GridMenuAction.DeleteSelectedRows);
    }

    private Task InsertRowsAsync(int count)
    {
        int last = -1;
        for (var i = 0; i < count; i++) last = _changes!.AddNewRow();
        FocusRow(last);
        return Task.CompletedTask;
    }

    private Task InsertManyAsync()
    {
        var cap = _svc.Options.InsertMultipleCap;
        if (GridDialogs.AskCount(_ctx.Owner, "Insert multiple rows", $"How many blank rows to add (1-{cap})?", cap) is { } n) return InsertRowsAsync(n);
        return Task.CompletedTask;
    }

    private void FocusRow(int key)
    {
        var view = _grid.Items.Cast<DataRowView>().FirstOrDefault(v => (int)v[KeyCol] == key);
        if (view is null) return;
        GridHelper.SelectOnly(_grid, view);
    }

    private Task BeginEdit(SelectionSnapshot snap)
    {
        if (snap.ContextRowKey is not { } key) return Task.CompletedTask;
        RejectApplied([key]);
        var ordinal = snap.ContextColumnOrdinal is { } c && _editableColumns!.Contains(c) ? c : _editableColumns!.Order().FirstOrDefault(-1);
        if (ordinal < 0) throw new InvalidOperationException("This row has no editable columns.");
        var item = _grid.Items.Cast<DataRowView>().First(v => (int)v[KeyCol] == key);
        var column = _grid.Columns.First(col => col.SortMemberPath == _names[ordinal]);
        _grid.ScrollIntoView(item, column);
        _grid.CurrentCell = new DataGridCellInfo(item, column);
        _grid.Focus();
        _grid.BeginEdit();
        return Task.CompletedTask;
    }

    private async Task BulkUpdateAsync(IReadOnlyList<int> keys)
    {
        RejectApplied(keys);
        if (GridDialogs.AskBulkUpdate(_ctx.Owner, keys.Count, _rs.Columns, _edit!.EditableColumnOrdinals) is not { } ask) return;
        var col = _rs.Columns[ask.Column];
        object? value;
        if (ask.Text is null)
        {
            if (!col.IsNullable) throw new FormatException($"Column '{col.Name}' does not allow NULL.");
            value = null;
        }
        else value = ValueParser.Parse(col, ask.Text);

        var request = new BulkUpdateRequest(keys, new Dictionary<int, object?> { [ask.Column] = value });
        var preview = await _svc.PreviewBulkUpdateAsync(request);
        if (preview.ExceedsHardCap) throw new InvalidOperationException($"Too many rows ({preview.AffectedRowCount}); the limit is {_svc.Options.HardCap}.");
        if (preview.RequiresConfirmation &&
            MessageBox.Show(_ctx.Owner, $"Set {col.Name} on {preview.AffectedRowCount} rows? (Pending in the grid until you apply.)", "Update rows", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        _touched.UnionWith(keys);
        _svc.StageBulkUpdate(request);
    }

    private string Unique(string name)
    {
        var n = string.IsNullOrEmpty(name) ? "(no name)" : name;
        if (n is KeyCol or StateCol) n += "_";
        var candidate = n;
        for (var i = 2; _table.Columns.Contains(candidate); i++) candidate = $"{n}_{i}";
        return candidate;
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return default;
    }
}
