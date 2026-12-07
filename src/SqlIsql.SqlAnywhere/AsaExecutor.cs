using System.Data.Odbc;
using System.Diagnostics;
using SqlIsql.Execution;

namespace SqlIsql.SqlAnywhere;

/// <summary>Runs scripts on an <see cref="AsaSession"/>. Never commits or rolls back by itself.</summary>
public sealed class AsaExecutor
{
    private readonly TruncationPlanner _truncation = new();

    public Task<ExecutionResult> ExecuteAsync(AsaSession session, ExecutionRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => Execute(session, request, cancellationToken), CancellationToken.None);

    private ExecutionResult Execute(AsaSession session, ExecutionRequest request, CancellationToken ct)
    {
        var batches = AsaScriptSplitter.Split(request.Sql);
        var resultSets = new List<ResultSetData>();
        var messages = new List<ExecutionMessage>();
        var outcomes = new List<StatementOutcome>();
        var total = Stopwatch.StartNew();
        var cancelled = false;
        var currentBatch = 0;

        void OnInfo(object _, OdbcInfoMessageEventArgs e)
        {
            foreach (OdbcError err in e.Errors) messages.Add(new ExecutionMessage(MessageSeverity.Info, StripDriverPrefix(err.Message), currentBatch));
        }

        session.Connection.InfoMessage += OnInfo;
        using var reg = ct.Register(() => session.Cancel());
        try
        {
            foreach (var batch in batches)
            {
                currentBatch = batch.Index;
                if (ct.IsCancellationRequested) { cancelled = true; break; }

                var clock = Stopwatch.StartNew();
                var ok = true;
                int? affected = null;
                try
                {
                    affected = RunStatement(session, batch, request, resultSets, messages, ct);
                    ApplyPendingRules(session, batch.Text);
                }
                catch (OdbcException ex) when (ct.IsCancellationRequested)
                {
                    _ = ex;
                    ok = false;
                    cancelled = true;
                }
                catch (OdbcException ex)
                {
                    ok = false;
                    foreach (OdbcError err in ex.Errors)
                        messages.Add(new ExecutionMessage(MessageSeverity.Error,
                            $"SQLCODE {err.NativeError}, SQLSTATE {err.SQLState}: {StripDriverPrefix(err.Message)}", batch.Index, err.NativeError));
                }
                catch (InvalidOperationException ex)
                {
                    ok = false;
                    messages.Add(new ExecutionMessage(MessageSeverity.Error, ex.Message, batch.Index));
                }

                clock.Stop();
                outcomes.Add(new StatementOutcome(batch.Index, ok, affected, clock.Elapsed));
                if (affected is not null)
                    messages.Add(new ExecutionMessage(MessageSeverity.Info, $"({affected} row{(affected == 1 ? "" : "s")} affected)", batch.Index));

                if (cancelled) break;
                if (!ok && request.OnError == ScriptErrorBehavior.Stop) break;
            }
        }
        finally
        {
            session.Connection.InfoMessage -= OnInfo;
        }

        if (cancelled) messages.Add(new ExecutionMessage(MessageSeverity.Warning, "Execution was cancelled by the user.", currentBatch));
        total.Stop();
        var stats = new ExecutionStatistics(total.Elapsed, outcomes.Count, resultSets.Count, resultSets.Sum(r => (long)r.Rows.RowCount), outcomes.Sum(o => (long)(o.AffectedRows ?? 0)));
        return new ExecutionResult(resultSets, messages, outcomes, stats, cancelled);
    }

    // DML marks the transaction pending; COMMIT/ROLLBACK and DDL (which SQL Anywhere commits implicitly) clear it.
    private static void ApplyPendingRules(AsaSession session, string sql)
    {
        switch (AsaSql.Classify(sql))
        {
            case AsaStatementKind.Dml: session.SetPending(true); break;
            case AsaStatementKind.Ddl:
            case AsaStatementKind.Commit:
            case AsaStatementKind.Rollback: session.SetPending(false); break;
        }
    }

    private int? RunStatement(AsaSession session, SqlBatch batch, ExecutionRequest request, List<ResultSetData> resultSets, List<ExecutionMessage> messages, CancellationToken ct)
    {
        using var cmd = session.CreateCommand(batch.Text);
        session.SetRunning(cmd);
        try
        {
            var clock = Stopwatch.StartNew();
            using var reader = cmd.ExecuteReader();
            var serverMs = clock.ElapsedMilliseconds;
            var ordinal = 0;
            var returnedRows = false;
            do
            {
                if (reader.FieldCount > 0)
                {
                    returnedRows = true;
                    clock.Restart();
                    var rs = ReadResultSet(reader, batch, ordinal, resultSets.Count, request.RowLimit);
                    resultSets.Add(rs);
                    messages.Add(new ExecutionMessage(MessageSeverity.Info,
                        $"Timing: server execute {serverMs:N0} ms; fetched {rs.Rows.RowCount:N0} rows in {clock.ElapsedMilliseconds:N0} ms{(rs.IsTruncated ? " (row limit reached)" : "")}. {FetchDiagnostics}", batch.Index));
                    ordinal++;
                }
            } while (reader.NextResult());

            // A SELECT reports its full row count here (not just the rows kept), so only count statements that returned no result set.
            return reader.RecordsAffected >= 0 && !returnedRows ? reader.RecordsAffected : null;
        }
        finally
        {
            session.SetRunning(null);
        }
    }

    private string FetchDiagnostics = "";

    private ResultSetData ReadResultSet(OdbcDataReader reader, SqlBatch batch, int ordinal, int index, RowLimit limit)
    {
        var meta = Stopwatch.StartNew();
        var columns = new List<ColumnMetadata>();
        for (var i = 0; i < reader.FieldCount; i++)
        {
            string type;
            try { type = reader.GetDataTypeName(i); } catch (Exception ex) when (ex is InvalidOperationException or OdbcException) { type = "unknown"; }
            var name = reader.GetName(i);
            columns.Add(new ColumnMetadata(i, string.IsNullOrEmpty(name) ? $"Column{i + 1}" : name, type, true, false, false, false));
        }

        var metaMs = meta.ElapsedMilliseconds;
        var store = new InMemoryResultRowStore(columns.Count);
        var policy = new RowLimitPolicy();
        var values = new object[columns.Count];
        var truncated = false;
        long read = 0;
        long readTicks = 0, getTicks = 0;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var t0 = Stopwatch.GetTimestamp();
            var more = reader.Read();
            readTicks += Stopwatch.GetTimestamp() - t0;
            if (!more) break;
            if (policy.HasReachedLimit(limit, read))
            {
                truncated = true;
                // Closing the cursor early is safe only for a lone SELECT; otherwise keep draining so later statements still run.
                if (_truncation.Plan(batch, ordinal) == TruncationAction.CancelCommand) break;
                continue;
            }

            var t1 = Stopwatch.GetTimestamp();
            reader.GetValues(values);
            getTicks += Stopwatch.GetTimestamp() - t1;

            var row = new object?[values.Length];
            for (var i = 0; i < values.Length; i++) row[i] = values[i] is DBNull ? null : values[i];
            store.Append(row);
            read++;
        }

        FetchDiagnostics = $"column metadata {metaMs:N0} ms; SQLFetch total {readTicks * 1000 / Stopwatch.Frequency:N0} ms; GetValues total {getTicks * 1000 / Stopwatch.Frequency:N0} ms";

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

    private static string StripDriverPrefix(string message)
    {
        var text = message.Trim();
        while (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close < 0) break;
            text = text[(close + 1)..].TrimStart();
        }

        return text;
    }
}
