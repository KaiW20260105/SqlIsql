using SqlIsql.Connections;
using SqlIsql.Execution;
using SqlIsql.Transactions;

namespace SqlIsql.GridEngine;

/// <summary>Decides, on an auxiliary connection, whether a result set can be edited safely.</summary>
public interface IEditabilityAnalyzer
{
    Task<EditabilityResult> AnalyzeAsync(ConnectionProfile profile, ResultSetData resultSet, CancellationToken cancellationToken = default);
}

/// <summary>Tracks unsaved grid edits per result set (distinct from uncommitted database changes).</summary>
public interface IChangeSet
{
    ChangeCounts Counts { get; }
    bool HasUnsavedEdits { get; }
    GridRowState GetRowState(int rowKey);
    /// <summary>Current (edited) value of a cell; new rows return only values that were set.</summary>
    object? GetValue(int rowKey, int columnOrdinal);
    /// <summary>Value as last read from the server (baseline), ignoring pending edits.</summary>
    object? GetOriginalValue(int rowKey, int columnOrdinal);
    /// <summary>Rows with unapplied edits, in ascending key order.</summary>
    IReadOnlyList<int> PendingRowKeys { get; }
    void MarkApplied(int rowKey);
    /// <summary>Flags a pending row as Conflict or Failed (edits are kept).</summary>
    void SetRowState(int rowKey, GridRowState state);
    /// <summary>Restricts which columns new/duplicated rows carry (columns the editability analysis allows).</summary>
    void ConfigureEditableColumns(IReadOnlySet<int> editableColumnOrdinals);
    /// <summary>Replaces the baseline with freshly read data; pending edits are kept.</summary>
    void ReplaceBaseline(ResultSetData refreshed);
    void EditCell(int rowKey, int columnOrdinal, object? newValue);
    int AddNewRow(IReadOnlyDictionary<int, object?>? initialValues = null);
    int DuplicateRow(int rowKey);
    void MarkForDelete(IReadOnlyCollection<int> rowKeys);
    void RevertRows(IReadOnlyCollection<int> rowKeys);
    void RevertAll();
    IReadOnlyList<CellChange> GetCellChanges(int rowKey);
    event EventHandler? Changed;
}

/// <summary>Builds one parameterised, keyed statement per row; throws/returns nothing if no safe predicate exists.</summary>
public interface IStatementBuilder
{
    GridStatement BuildInsert(EditabilityResult editability, IReadOnlyList<ColumnMetadata> columns, int rowKey, IReadOnlyDictionary<int, object?> values);
    GridStatement BuildUpdate(EditabilityResult editability, IReadOnlyList<ColumnMetadata> columns, int rowKey, IReadOnlyList<CellChange> changes, IReadOnlyDictionary<int, object?> originalKeyValues);
    GridStatement BuildDelete(EditabilityResult editability, IReadOnlyList<ColumnMetadata> columns, int rowKey, IReadOnlyDictionary<int, object?> originalKeyValues);
}

/// <summary>Executes statements on the tab's own session; never commits; uses a named savepoint.</summary>
public interface IApplyCoordinator
{
    Task<ApplyResult> ApplyAsync(ISqlSession session, IReadOnlyList<GridStatement> statements, GridEditOptions options, CancellationToken cancellationToken = default);
}

public interface IConcurrencyClassifier
{
    ConcurrencyOutcome Classify(GridStatement statement, int affectedRows, Exception? error);
}

public interface IRefreshRebaser
{
    RebaseResult Rebase(IChangeSet changes, ResultSetData refreshed);
}

public interface IBulkUpdatePreviewBuilder
{
    BulkUpdatePreview Build(EditabilityResult editability, ResultSetData resultSet, BulkUpdateRequest request, GridEditOptions options);
}

public interface IRowSelectionModel
{
    IReadOnlyList<int> SelectedRowKeys { get; }
    void Select(int rowKey);
    void ToggleSelect(int rowKey);
    void SelectRange(int fromRowKey, int toRowKey);
    void SelectAll();
    void Clear();
    /// <summary>Right-click on an unselected row re-targets the selection to that row; on a selected row it keeps the selection.</summary>
    SelectionSnapshot CaptureForContextMenu(int rowKeyUnderCursor, int? columnOrdinal);
}

public interface IGridContextMenuModel
{
    IReadOnlyList<GridMenuItemState> GetItems(SelectionSnapshot selection, EditabilityResult editability, bool sessionIsUsable);
    Task ExecuteAsync(GridMenuAction action, SelectionSnapshot selection, CancellationToken cancellationToken = default);
}

/// <summary>Facade used by view models to run grid edits end to end.</summary>
public interface IGridEditService
{
    Task<EditabilityResult> PrepareAsync(ISqlSession session, ResultSetData resultSet, CancellationToken cancellationToken = default);
    Task<BulkUpdatePreview> PreviewBulkUpdateAsync(BulkUpdateRequest request, CancellationToken cancellationToken = default);
    Task<ApplyResult> ApplyAsync(CancellationToken cancellationToken = default);
    void Revert(IReadOnlyCollection<int> rowKeys);
}

/// <summary>Abstraction over the visual grid control so the control can be swapped (decisions §2.5).</summary>
public interface IResultGrid
{
    void Bind(ResultSetData resultSet, EditabilityResult editability);
    IReadOnlyList<int> GetSelectedRowKeys();
    void SetRowState(int rowKey, GridRowState state);
    void SetReadOnly(string reason);
    event EventHandler<SelectionSnapshot>? ContextMenuRequested;
}
