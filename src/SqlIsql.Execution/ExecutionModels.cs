namespace SqlIsql.Execution;

public enum RowLimitKind
{
    Fixed,
    Unlimited
}

/// <summary>Maximum number of rows fetched per result set. The user's SQL text is never rewritten to apply it.</summary>
public sealed record RowLimit(RowLimitKind Kind, int Value = 0)
{
    public static RowLimit Rows100 { get; } = new(RowLimitKind.Fixed, 100);
    public static RowLimit Rows500 { get; } = new(RowLimitKind.Fixed, 500);
    public static RowLimit Rows1000 { get; } = new(RowLimitKind.Fixed, 1000);
    public static RowLimit Unlimited { get; } = new(RowLimitKind.Unlimited);
}

public enum ExecutionScope
{
    AllText,
    SelectedText
}

public enum ScriptErrorBehavior
{
    Stop,
    Continue
}

public sealed record ExecutionRequest(
    string Sql,
    ExecutionScope Scope,
    RowLimit RowLimit,
    ScriptErrorBehavior OnError = ScriptErrorBehavior.Stop);

/// <summary>One client-side batch (script split on GO).</summary>
public sealed record SqlBatch(int Index, string Text, int StartLine);

public enum MessageSeverity
{
    Info,
    Warning,
    Error
}

public sealed record ExecutionMessage(
    MessageSeverity Severity,
    string Text,
    int BatchIndex,
    int? ErrorNumber = null,
    int? ErrorClass = null,
    int? ErrorState = null,
    int? LineNumber = null,
    string? Procedure = null);

/// <summary>Column description including the facts needed to decide grid editability.</summary>
public sealed record ColumnMetadata(
    int Ordinal,
    string Name,
    string SqlTypeName,
    bool IsNullable,
    bool IsIdentity,
    bool IsComputed,
    bool IsRowVersion,
    int? MaxLength = null,
    int? Precision = null,
    int? Scale = null,
    string? BaseSchema = null,
    string? BaseTable = null,
    string? BaseColumn = null);

/// <summary>Virtual row storage (array-backed, not DataTable) so very large results stay bounded in memory.</summary>
public interface IResultRowStore
{
    int RowCount { get; }
    int ColumnCount { get; }
    object? GetValue(int rowIndex, int columnIndex);
    void Append(IReadOnlyList<object?> row);
}

public sealed class ResultSetData
{
    public required int Index { get; init; }
    public required int SourceBatchIndex { get; init; }
    public required IReadOnlyList<ColumnMetadata> Columns { get; init; }
    public required IResultRowStore Rows { get; init; }
    public bool IsTruncated { get; init; }
    public string? SourceSql { get; init; }
}

public sealed record StatementOutcome(int BatchIndex, bool Succeeded, int? AffectedRows, TimeSpan Duration);

public sealed record ExecutionStatistics(
    TimeSpan TotalDuration,
    int BatchCount,
    int ResultSetCount,
    long RowsReturned,
    long RowsAffected);

public sealed record ExecutionResult(
    IReadOnlyList<ResultSetData> ResultSets,
    IReadOnlyList<ExecutionMessage> Messages,
    IReadOnlyList<StatementOutcome> Outcomes,
    ExecutionStatistics Statistics,
    bool WasCancelled);

public sealed record ExecutionProgress(int BatchIndex, int BatchCount, long RowsReadInCurrentResultSet);

public enum CancelOutcome
{
    NotRunning,
    CancelRequested,
    Failed
}

/// <summary>What to do when the row limit is reached while a result is still streaming.</summary>
public enum TruncationAction
{
    None,
    CancelCommand,
    DrainAndDiscard
}
