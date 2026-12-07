using System.Data;
using SqlIsql.Execution;

namespace SqlIsql.GridEngine;

public enum GridRowState
{
    Clean,
    Modified,
    New,
    PendingDelete,
    Applied,
    Conflict,
    Failed
}

public enum RowIdentityKind
{
    PrimaryKey,
    UniqueKey,
    RowVersion
}

/// <summary>Key columns that safely identify a row. Absent => editing is disabled (fail closed).</summary>
public sealed record RowIdentity(RowIdentityKind Kind, IReadOnlyList<string> KeyColumns);

public sealed record TableReference(string? Server, string? Database, string Schema, string Table);

public enum EditabilityStatus
{
    Editable,
    ReadOnly
}

public enum ReadOnlyReason
{
    None,
    NoSingleBaseTable,
    JoinQuery,
    AggregateOrDistinct,
    NoReliableKey,
    KeyColumnsNotInResult,
    ViewNotUpdatable,
    InsufficientPermissions,
    ResultTruncatedKeyAmbiguity,
    AnalysisFailed
}

public sealed record EditabilityResult(
    EditabilityStatus Status,
    ReadOnlyReason Reason,
    TableReference? Table,
    RowIdentity? Identity,
    IReadOnlyList<int> EditableColumnOrdinals,
    string? Explanation);

public sealed class GridEditOptions
{
    public int ConfirmThreshold { get; init; } = 20;
    public int LargeOperationThreshold { get; init; } = 100;
    public int HardCap { get; init; } = 10_000;
    public int InsertMultipleCap { get; init; } = 100;
    public bool AllOrNothing { get; init; } = true;
}

public sealed record GridParameter(string Name, SqlDbType Type, object? Value, int? Size = null, byte? Precision = null, byte? Scale = null);

public enum GridStatementKind
{
    Insert,
    Update,
    Delete
}

/// <summary>One parameterised statement for exactly one row; expected affected rows is always 1.</summary>
public sealed record GridStatement(
    GridStatementKind Kind,
    int RowKey,
    string Sql,
    IReadOnlyList<GridParameter> Parameters,
    int ExpectedAffectedRows = 1);

public sealed record GridStatementOutcome(int RowKey, GridRowState ResultingState, int AffectedRows, string? ErrorMessage);

public sealed record ApplyResult(
    bool Succeeded,
    IReadOnlyList<GridStatementOutcome> Outcomes,
    bool RolledBackToSavepoint,
    string? Message);

public enum ConcurrencyOutcome
{
    None,
    RowChangedOrDeleted,
    ConstraintViolation,
    Other
}

/// <summary>Stable snapshot of the intended rows, captured when the context menu opens.</summary>
public sealed record SelectionSnapshot(
    IReadOnlyList<int> RowKeys,
    int? ContextRowKey,
    int? ContextColumnOrdinal);

public enum GridMenuAction
{
    InsertRow,
    InsertMultipleRows,
    UpdateRow,
    UpdateSelectedRows,
    DeleteRow,
    DeleteSelectedRows,
    CopyRows,
    DuplicateRow,
    RevertChanges
}

public sealed record GridMenuItemState(GridMenuAction Action, bool IsEnabled, string? DisabledReason);

public sealed record BulkUpdateRequest(
    IReadOnlyList<int> RowKeys,
    IReadOnlyDictionary<int, object?> NewValuesByColumn);

public sealed record BulkUpdatePreview(
    int AffectedRowCount,
    IReadOnlyList<string> ColumnNames,
    IReadOnlyList<GridStatement> Statements,
    bool RequiresConfirmation,
    bool ExceedsHardCap);

/// <summary>A rebased view of edits after refresh; unsaved edits are never silently dropped.</summary>
public sealed record RebaseResult(int Preserved, int Conflicts, IReadOnlyList<int> ConflictRowKeys);

public sealed record ChangeCounts(int Modified, int New, int PendingDelete);

public sealed record CellChange(int RowKey, int ColumnOrdinal, object? OldValue, object? NewValue);
