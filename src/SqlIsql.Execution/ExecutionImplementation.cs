using System.Diagnostics;
using Microsoft.Data.SqlClient;
using SqlIsql.Connections;

namespace SqlIsql.Execution;

/// <summary>Tracks the command currently running on each session so it can be cancelled from another thread.</summary>
public interface IRunningQueryRegistry
{
    RunningQuery Begin(SessionId sessionId);
    void End(SessionId sessionId);
}

public sealed class RunningQuery
{
    private volatile SqlCommand? _command;
    public bool CancelRequested { get; private set; }
    public void SetCommand(SqlCommand? command) => _command = command;

    public bool RequestCancel()
    {
        CancelRequested = true;
        var cmd = _command;
        if (cmd is null) return true;
        try { cmd.Cancel(); return true; }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException) { return false; }
    }
}

public sealed class QueryCancellationService : IQueryCancellationService, IRunningQueryRegistry
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<SessionId, RunningQuery> _running = new();

    public RunningQuery Begin(SessionId sessionId)
    {
        var q = new RunningQuery();
        _running[sessionId] = q;
        return q;
    }

    public void End(SessionId sessionId) => _running.TryRemove(sessionId, out _);

    public bool IsRunning(SessionId sessionId) => _running.ContainsKey(sessionId);

    public Task<CancelOutcome> CancelAsync(SessionId sessionId, CancellationToken cancellationToken = default)
    {
        if (!_running.TryGetValue(sessionId, out var q)) return Task.FromResult(CancelOutcome.NotRunning);
        return Task.FromResult(q.RequestCancel() ? CancelOutcome.CancelRequested : CancelOutcome.Failed);
    }
}

public sealed class RowLimitPolicy : IRowLimitPolicy
{
    public bool HasReachedLimit(RowLimit limit, long rowsRead) =>
        limit.Kind == RowLimitKind.Fixed && rowsRead >= limit.Value;
}

public sealed class TruncationPlanner : ITruncationPlanner
{
    // Cancelling aborts the rest of the batch, so it is only safe for a lone, read-only SELECT.
    public TruncationAction Plan(SqlBatch batch, int resultSetOrdinalWithinBatch)
    {
        if (resultSetOrdinalWithinBatch != 0) return TruncationAction.DrainAndDiscard;
        var text = SqlTextScanner.StripCommentsAndLiterals(batch.Text).Trim().TrimEnd(';').Trim();
        if (text.Contains(';')) return TruncationAction.DrainAndDiscard;
        var words = System.Text.RegularExpressions.Regex.Matches(text, @"[A-Za-z_@#][A-Za-z0-9_@#$]*")
            .Select(m => m.Value.ToUpperInvariant()).ToList();
        if (words.Count == 0 || words[0] != "SELECT") return TruncationAction.DrainAndDiscard;
        if (words.Count(w => w == "SELECT") != 1) return TruncationAction.DrainAndDiscard;
        string[] unsafeWords = ["INSERT", "UPDATE", "DELETE", "EXEC", "EXECUTE", "MERGE", "INTO", "DROP", "CREATE", "ALTER", "TRUNCATE", "SET", "COMMIT", "ROLLBACK", "BEGIN", "SAVE"];
        return words.Any(w => unsafeWords.Contains(w)) ? TruncationAction.DrainAndDiscard : TruncationAction.CancelCommand;
    }
}

public sealed class SqlErrorTranslator : ISqlErrorTranslator
{
    public ExecutionMessage Translate(SqlException exception, int batchIndex) => FromError(exception.Errors[0], batchIndex);

    public IReadOnlyList<ExecutionMessage> TranslateAll(SqlException exception, int batchIndex) =>
        exception.Errors.Cast<SqlError>().Select(e => FromError(e, batchIndex)).ToList();

    public ExecutionMessage TranslateInfo(SqlInfoMessageEventArgs info, int batchIndex)
    {
        var first = info.Errors.Count > 0 ? info.Errors[0] : null;
        var severity = first is { Class: > 0 } ? MessageSeverity.Warning : MessageSeverity.Info;
        return new ExecutionMessage(severity, info.Message, batchIndex,
            first?.Number, first?.Class, first?.State, first?.LineNumber, NullIfEmpty(first?.Procedure));
    }

    private static ExecutionMessage FromError(SqlError e, int batchIndex) =>
        new(e.Class > 10 ? MessageSeverity.Error : e.Class > 0 ? MessageSeverity.Warning : MessageSeverity.Info,
            e.Message, batchIndex, e.Number, e.Class, e.State, e.LineNumber, NullIfEmpty(e.Procedure));

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}

public sealed class ExecutionStatisticsCollector : IExecutionStatisticsCollector
{
    private readonly Stopwatch _clock = new();
    private int _batches;
    private int _resultSets;
    private long _rowsReturned;
    private long _rowsAffected;

    public void Start()
    {
        _batches = 0; _resultSets = 0; _rowsReturned = 0; _rowsAffected = 0;
        _clock.Restart();
    }

    public void RecordBatch(StatementOutcome outcome)
    {
        _batches++;
        _rowsAffected += outcome.AffectedRows ?? 0;
    }

    public void RecordResultSet(ResultSetData resultSet)
    {
        _resultSets++;
        _rowsReturned += resultSet.Rows.RowCount;
    }

    public ExecutionStatistics Stop()
    {
        _clock.Stop();
        return new ExecutionStatistics(_clock.Elapsed, _batches, _resultSets, _rowsReturned, _rowsAffected);
    }
}

public sealed class InMemoryResultRowStore(int columnCount = 0) : IResultRowStore
{
    private readonly List<object?[]> _rows = [];

    public int RowCount => _rows.Count;
    public int ColumnCount => columnCount;
    public object? GetValue(int rowIndex, int columnIndex) => _rows[rowIndex][columnIndex];
    public void Append(IReadOnlyList<object?> row) => _rows.Add(row.ToArray());
}

/// <summary>Runs scripts on the tab's own connection. Never issues COMMIT/ROLLBACK itself.</summary>
public sealed class SqlExecutor(
    IScriptSplitter scriptSplitter,
    IRowLimitPolicy rowLimitPolicy,
    ITruncationPlanner truncationPlanner,
    ISqlErrorTranslator errorTranslator,
    IExecutionStatisticsCollector statisticsCollector,
    IRunningQueryRegistry? registry = null) : ISqlExecutor
{
    public async Task<ExecutionResult> ExecuteAsync(
        ISqlSession session,
        ExecutionRequest request,
        IProgress<ExecutionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var batches = scriptSplitter.Split(request.Sql);
        var resultSets = new List<ResultSetData>();
        var messages = new List<ExecutionMessage>();
        var outcomes = new List<StatementOutcome>();
        var connection = session.UnderlyingConnection;
        var running = registry?.Begin(session.Id) ?? new RunningQuery();
        var currentBatch = 0;
        var cancelled = false;

        void OnInfo(object _, SqlInfoMessageEventArgs e) => messages.Add(errorTranslator.TranslateInfo(e, currentBatch));
        connection.InfoMessage += OnInfo;
        using var reg = cancellationToken.Register(() => running.RequestCancel());
        statisticsCollector.Start();
        try
        {
            foreach (var batch in batches)
            {
                currentBatch = batch.Index;
                if (running.CancelRequested || cancellationToken.IsCancellationRequested) { cancelled = true; break; }
                progress?.Report(new ExecutionProgress(batch.Index, batches.Count, 0));

                var clock = Stopwatch.StartNew();
                var ok = true;
                int? affected = null;
                try
                {
                    affected = await RunBatchAsync(connection, batch, request, resultSets, running, progress, batches.Count).ConfigureAwait(false);
                }
                catch (SqlException ex) when (running.CancelRequested || cancellationToken.IsCancellationRequested)
                {
                    _ = ex;
                    ok = false;
                    cancelled = true;
                }
                catch (SqlException ex)
                {
                    ok = false;
                    messages.AddRange(errorTranslator.TranslateAll(ex, batch.Index));
                }
                clock.Stop();

                var outcome = new StatementOutcome(batch.Index, ok, affected, clock.Elapsed);
                outcomes.Add(outcome);
                statisticsCollector.RecordBatch(outcome);

                if (affected is not null)
                    messages.Add(new ExecutionMessage(MessageSeverity.Info, $"({affected} row{(affected == 1 ? "" : "s")} affected)", batch.Index));

                if (cancelled) break;
                if (!ok && connection.State != System.Data.ConnectionState.Open)
                {
                    await session.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                    break;
                }
                if (!ok && request.OnError == ScriptErrorBehavior.Stop) break;
            }
        }
        finally
        {
            connection.InfoMessage -= OnInfo;
            registry?.End(session.Id);
        }

        if (cancelled)
            messages.Add(new ExecutionMessage(MessageSeverity.Warning, "Execution was cancelled by the user.", currentBatch));

        foreach (var rs in resultSets) statisticsCollector.RecordResultSet(rs);
        return new ExecutionResult(resultSets, messages, outcomes, statisticsCollector.Stop(), cancelled);
    }

    private async Task<int?> RunBatchAsync(
        SqlConnection connection, SqlBatch batch, ExecutionRequest request,
        List<ResultSetData> resultSets, RunningQuery running, IProgress<ExecutionProgress>? progress, int batchCount)
    {
        await using var cmd = new SqlCommand(batch.Text, connection) { CommandTimeout = 0 };
        running.SetCommand(cmd);
        try
        {
            await using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            var ordinal = 0;
            var returnedRows = false;
            do
            {
                if (reader.FieldCount > 0)
                {
                    returnedRows = true;
                    resultSets.Add(await ReadResultSetAsync(reader, cmd, batch, ordinal, resultSets.Count, request.RowLimit, progress, batchCount).ConfigureAwait(false));
                    ordinal++;
                }
            } while (await reader.NextResultAsync().ConfigureAwait(false));

            // A SELECT reports its full row count here (not just the rows kept), so only count statements that returned no result set.
            return reader.RecordsAffected >= 0 && !returnedRows ? reader.RecordsAffected : null;
        }
        finally
        {
            running.SetCommand(null);
        }
    }

    private async Task<ResultSetData> ReadResultSetAsync(
        SqlDataReader reader, SqlCommand cmd, SqlBatch batch, int ordinal, int index, RowLimit limit,
        IProgress<ExecutionProgress>? progress, int batchCount)
    {
        var schema = reader.GetColumnSchema();
        var columns = schema.Select((c, i) => new ColumnMetadata(
            i, c.ColumnName ?? $"Column{i + 1}", c.DataTypeName ?? "unknown",
            c.AllowDBNull ?? true, c.IsIdentity ?? false, c.IsExpression ?? false,
            string.Equals(c.DataTypeName, "timestamp", StringComparison.OrdinalIgnoreCase),
            c.ColumnSize, c.NumericPrecision, c.NumericScale)).ToList();

        var store = new InMemoryResultRowStore(columns.Count);
        var truncated = false;
        var action = TruncationAction.None;
        var values = new object[columns.Count];
        long read = 0;

        try
        {
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                if (truncated)
                {
                    if (action == TruncationAction.CancelCommand) break;
                    continue;
                }
                if (rowLimitPolicy.HasReachedLimit(limit, read))
                {
                    truncated = true;
                    action = truncationPlanner.Plan(batch, ordinal);
                    if (action == TruncationAction.CancelCommand)
                    {
                        try { cmd.Cancel(); } catch (InvalidOperationException) { }
                        break;
                    }
                    continue;
                }

                reader.GetValues(values);
                var row = new object?[values.Length];
                for (var i = 0; i < values.Length; i++) row[i] = values[i] is DBNull ? null : values[i];
                store.Append(row);
                read++;
                if (read % 1000 == 0) progress?.Report(new ExecutionProgress(batch.Index, batchCount, read));
            }
        }
        catch (SqlException) when (truncated && action == TruncationAction.CancelCommand)
        {
            // Expected: the attention we sent to stop streaming surfaces as an error.
        }

        return new ResultSetData
        {
            Index = index,
            SourceBatchIndex = batch.Index,
            Columns = columns,
            Rows = store,
            IsTruncated = truncated,
            SourceSql = ordinal == 0 ? batch.Text : null
        };
    }
}
