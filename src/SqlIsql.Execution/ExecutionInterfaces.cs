using Microsoft.Data.SqlClient;
using SqlIsql.Connections;

namespace SqlIsql.Execution;

public interface IScriptSplitter
{
    /// <summary>Splits on GO separators outside strings/comments. Statement text is never altered.</summary>
    IReadOnlyList<SqlBatch> Split(string script);
}

public interface ISqlExecutor
{
    /// <summary>Executes on the tab's own session. Must never commit or roll back (see transaction design).</summary>
    Task<ExecutionResult> ExecuteAsync(
        ISqlSession session,
        ExecutionRequest request,
        IProgress<ExecutionProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public interface IQueryCancellationService
{
    bool IsRunning(SessionId sessionId);
    Task<CancelOutcome> CancelAsync(SessionId sessionId, CancellationToken cancellationToken = default);
}

public interface IRowLimitPolicy
{
    bool HasReachedLimit(RowLimit limit, long rowsRead);
}

/// <summary>Decides cancel vs. drain when truncating (cancel would also abort later statements in the batch).</summary>
public interface ITruncationPlanner
{
    TruncationAction Plan(SqlBatch batch, int resultSetOrdinalWithinBatch);
}

public interface ISqlErrorTranslator
{
    ExecutionMessage Translate(SqlException exception, int batchIndex);
    /// <summary>One message per server error in the exception (a batch can raise several).</summary>
    IReadOnlyList<ExecutionMessage> TranslateAll(SqlException exception, int batchIndex);
    ExecutionMessage TranslateInfo(SqlInfoMessageEventArgs info, int batchIndex);
}

public interface IExecutionStatisticsCollector
{
    void Start();
    void RecordBatch(StatementOutcome outcome);
    void RecordResultSet(ResultSetData resultSet);
    ExecutionStatistics Stop();
}
