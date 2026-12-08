using System.Text;
using SqlIsql.Connections;
using SqlIsql.Execution;
using SqlIsql.Transactions;

namespace SqlIsql.GridEngine;

/// <summary>Selection by stable row key (not by display position), so sorting and filtering never retarget operations.</summary>
public sealed class RowSelectionModel(Func<IReadOnlyList<int>> displayOrder) : IRowSelectionModel
{
    private readonly HashSet<int> _selected = [];
    private int? _anchor;

    public IReadOnlyList<int> SelectedRowKeys => displayOrder().Where(_selected.Contains).ToList();

    public void Select(int rowKey)
    {
        _selected.Clear();
        _selected.Add(rowKey);
        _anchor = rowKey;
    }

    public void ToggleSelect(int rowKey)
    {
        if (!_selected.Remove(rowKey)) _selected.Add(rowKey);
        _anchor = rowKey;
    }

    /// <summary>Shift+Click: replaces the selection with the display range between the two rows (inclusive).</summary>
    public void SelectRange(int fromRowKey, int toRowKey)
    {
        var order = displayOrder();
        var a = IndexOf(order, fromRowKey);
        var b = IndexOf(order, toRowKey);
        _selected.Clear();
        for (var i = Math.Min(a, b); i <= Math.Max(a, b); i++) _selected.Add(order[i]);
        _anchor = fromRowKey;
    }

    public void SelectAll()
    {
        _selected.Clear();
        foreach (var k in displayOrder()) _selected.Add(k);
    }

    public void Clear()
    {
        _selected.Clear();
        _anchor = null;
    }

    public SelectionSnapshot CaptureForContextMenu(int rowKeyUnderCursor, int? columnOrdinal)
    {
        if (!_selected.Contains(rowKeyUnderCursor)) Select(rowKeyUnderCursor);
        return new SelectionSnapshot(SelectedRowKeys.ToArray(), rowKeyUnderCursor, columnOrdinal);
    }

    private static int IndexOf(IReadOnlyList<int> order, int key)
    {
        for (var i = 0; i < order.Count; i++) if (order[i] == key) return i;
        throw new ArgumentException($"Row {key} is not displayed.", nameof(key));
    }
}

public static class GridClipboardFormatter
{
    /// <summary>Comma-separated text with a header row; NULL is written as NULL, numbers and binary bare, other values single-quoted.</summary>
    public static string FormatRows(IReadOnlyList<ColumnMetadata> columns, IChangeSet changes, IReadOnlyCollection<int> rowKeys, bool includeHeader = true)
    {
        var sb = new StringBuilder();
        if (includeHeader) sb.AppendLine(string.Join(',', columns.Select(c => c.Name)));
        foreach (var key in rowKeys)
            sb.AppendLine(string.Join(',', columns.Select(c => FormatLiteral(changes.GetValue(key, c.Ordinal)))));
        return sb.ToString();
    }

    public static string FormatLiteral(object? value) => value switch
    {
        null or DBNull => "NULL",
        bool b => b ? "1" : "0",
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal =>
            ((IFormattable)value).ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => "'" + FormatCell(value).Replace("'", "''") + "'"
    };

    public static string FormatCell(object? value) => value switch
    {
        null => "",
        bool flag => flag ? "1" : "0",
        byte[] b => "0x" + Convert.ToHexString(b),
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.fff"),
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}

public sealed class GridContextMenuModel(IChangeSet changes, IReadOnlyList<ColumnMetadata> columns, Action<string>? copyToClipboard = null) : IGridContextMenuModel
{
    private EditabilityResult? _lastEditability;
    private bool _lastSessionUsable;
    private IReadOnlyList<GridMenuItemState> _lastItems = [];

    public IReadOnlyList<GridMenuItemState> GetItems(SelectionSnapshot selection, EditabilityResult editability, bool sessionIsUsable)
    {
        _lastEditability = editability;
        _lastSessionUsable = sessionIsUsable;
        var n = selection.RowKeys.Count;
        var editBlock = editability.Status != EditabilityStatus.Editable
            ? "Read-only: " + (editability.Explanation ?? editability.Reason.ToString())
            : !sessionIsUsable ? "The connection is not available." : null;

        GridMenuItemState Edit(GridMenuAction a, bool needsOne = false, bool needsMany = false, bool anyRow = false)
        {
            var reason = editBlock;
            if (reason is null && needsOne && n != 1) reason = "Select exactly one row.";
            if (reason is null && needsMany && n < 2) reason = "Select two or more rows.";
            if (reason is null && anyRow && n < 1) reason = "Select at least one row.";
            return new GridMenuItemState(a, reason is null, reason);
        }

        _lastItems =
        [
            Edit(GridMenuAction.InsertRow),
            Edit(GridMenuAction.InsertMultipleRows),
            Edit(GridMenuAction.UpdateRow, needsOne: true),
            Edit(GridMenuAction.UpdateSelectedRows, needsMany: true),
            Edit(GridMenuAction.DeleteRow, needsOne: true),
            Edit(GridMenuAction.DeleteSelectedRows, needsMany: true),
            new GridMenuItemState(GridMenuAction.CopyRows, n >= 1, n >= 1 ? null : "Select at least one row."),
            Edit(GridMenuAction.DuplicateRow, needsOne: true),
            Edit(GridMenuAction.RevertChanges, anyRow: true)
        ];
        return _lastItems;
    }

    /// <summary>Runs actions that need no extra user input, on the snapshot taken when the menu opened.</summary>
    public Task ExecuteAsync(GridMenuAction action, SelectionSnapshot selection, CancellationToken cancellationToken = default)
    {
        var state = _lastItems.FirstOrDefault(i => i.Action == action)
            ?? throw new InvalidOperationException("Call GetItems before executing a menu action.");
        if (!state.IsEnabled) throw new InvalidOperationException(state.DisabledReason ?? "The action is not available.");
        _ = _lastEditability; _ = _lastSessionUsable;

        switch (action)
        {
            case GridMenuAction.InsertRow: changes.AddNewRow(); break;
            case GridMenuAction.DuplicateRow: changes.DuplicateRow(selection.RowKeys[0]); break;
            case GridMenuAction.DeleteRow or GridMenuAction.DeleteSelectedRows: changes.MarkForDelete(selection.RowKeys); break;
            case GridMenuAction.RevertChanges: changes.RevertRows(selection.RowKeys); break;
            case GridMenuAction.CopyRows:
                copyToClipboard?.Invoke(GridClipboardFormatter.FormatRows(columns, changes, selection.RowKeys));
                break;
            default:
                throw new NotSupportedException($"{action} needs user input; use the editor dialogs (ChangeSet.EditCell / IGridEditService.PreviewBulkUpdateAsync / ChangeSet.AddNewRow).");
        }
        return Task.CompletedTask;
    }
}

/// <summary>Runs grid edits end to end on the tab's own session. Never commits.</summary>
public sealed class GridEditService(
    IEditabilityAnalyzer analyzer,
    IStatementBuilder statementBuilder,
    IApplyCoordinator applyCoordinator,
    IBulkUpdatePreviewBuilder previewBuilder) : IGridEditService
{
    private ISqlSession? _session;
    private ResultSetData? _resultSet;
    private EditabilityResult? _editability;
    private ChangeSet? _changes;

    public GridEditOptions Options { get; set; } = new();
    public IChangeSet? Changes => _changes;
    public EditabilityResult? Editability => _editability;

    public async Task<EditabilityResult> PrepareAsync(ISqlSession session, ResultSetData resultSet, CancellationToken cancellationToken = default)
    {
        _session = session;
        _resultSet = resultSet;
        _changes = new ChangeSet(resultSet);
        var profile = session.CurrentDatabase is { } db ? session.Profile with { Database = db } : session.Profile;
        _editability = await analyzer.AnalyzeAsync(profile, resultSet, cancellationToken).ConfigureAwait(false);
        _changes.ConfigureEditableColumns(_editability.EditableColumnOrdinals.ToHashSet());
        return _editability;
    }

    public Task<BulkUpdatePreview> PreviewBulkUpdateAsync(BulkUpdateRequest request, CancellationToken cancellationToken = default)
    {
        var (rs, e, _) = Require();
        return Task.FromResult(previewBuilder.Build(e, rs, request, Options));
    }

    /// <summary>Applies a previously previewed bulk update as pending cell edits (nothing is sent to the server yet).</summary>
    public void StageBulkUpdate(BulkUpdateRequest request)
    {
        var (_, _, cs) = Require();
        foreach (var key in request.RowKeys.Distinct())
            foreach (var (col, value) in request.NewValuesByColumn) cs.EditCell(key, col, value);
    }

    /// <summary>The statements "Apply" would send, in order. Nothing is executed.</summary>
    public IReadOnlyList<GridStatement> PreviewStatements() => BuildStatements();

    private List<GridStatement> BuildStatements()
    {
        var (rs, e, cs) = Require();
        var statements = new List<GridStatement>();
        foreach (var key in cs.PendingRowKeys)
        {
            switch (cs.GetRowState(key))
            {
                case GridRowState.New:
                    statements.Add(statementBuilder.BuildInsert(e, rs.Columns, key, cs.GetNewRowValues(key)));
                    break;
                case GridRowState.PendingDelete:
                    statements.Add(statementBuilder.BuildDelete(e, rs.Columns, key, KeyValues.For(e, rs, key, cs.GetOriginalValue)));
                    break;
                default:
                    statements.Add(statementBuilder.BuildUpdate(e, rs.Columns, key, cs.GetCellChanges(key), KeyValues.For(e, rs, key, cs.GetOriginalValue)));
                    break;
            }
        }

        return statements;
    }

    public async Task<ApplyResult> ApplyAsync(CancellationToken cancellationToken = default)
    {
        var (_, _, cs) = Require();
        var statements = BuildStatements();
        var result = await applyCoordinator.ApplyAsync(_session!, statements, Options, cancellationToken).ConfigureAwait(false);
        foreach (var o in result.Outcomes)
        {
            if (o.ResultingState == GridRowState.Applied) cs.MarkApplied(o.RowKey);
            else if (o.ResultingState is GridRowState.Conflict or GridRowState.Failed) cs.SetRowState(o.RowKey, o.ResultingState);
        }
        return result;
    }

    public void Revert(IReadOnlyCollection<int> rowKeys) => Require().changes.RevertRows(rowKeys);

    /// <summary>Adapter so the close guard can ask about / apply / discard unsaved grid edits.</summary>
    public IUnsavedEditsSource AsUnsavedEditsSource() => new EditsSource(this);
    private (ResultSetData rs, EditabilityResult e, ChangeSet changes) Require() =>
        _resultSet is null || _editability is null || _changes is null
            ? throw new InvalidOperationException("Call PrepareAsync first.")
            : (_resultSet, _editability, _changes);

    private sealed class EditsSource(GridEditService svc) : IUnsavedEditsSource
    {
        public SessionId SessionId => svc._session!.Id;
        public bool HasUnsavedEdits => svc._changes?.HasUnsavedEdits ?? false;
        public int UnsavedEditCount => svc._changes is null ? 0 : svc._changes.Counts.Modified + svc._changes.Counts.New + svc._changes.Counts.PendingDelete;
        public async Task ApplyAsync(CancellationToken cancellationToken = default)
        {
            var r = await svc.ApplyAsync(cancellationToken).ConfigureAwait(false);
            if (!r.Succeeded) throw new InvalidOperationException(r.Message ?? "Grid edits could not be applied.");
        }
        public void Discard() => svc._changes?.RevertAll();
    }
}
