using Shouldly;
using SqlIsql.Connections;
using SqlIsql.Testing;

namespace SqlIsql.Execution.Tests;

public class ScriptSplitterTests
{
    private readonly ScriptSplitter _s = new();

    [Fact]
    public void Splits_on_go_lines_case_insensitively_and_tracks_start_lines()
    {
        var b = _s.Split("SELECT 1\nGO\nselect 2\ngo\n\nSELECT 3");
        b.Select(x => x.Text).ShouldBe(["SELECT 1", "select 2", "SELECT 3"]);
        b.Select(x => x.StartLine).ShouldBe([1, 3, 6]);
    }

    [Fact]
    public void Ignores_go_inside_strings_comments_and_identifiers_and_when_not_alone()
    {
        _s.Split("SELECT '\nGO\n'").Count.ShouldBe(1);
        _s.Split("/*\nGO\n*/ SELECT 1").Count.ShouldBe(1);
        _s.Split("SELECT [a\nGO\nb]").Count.ShouldBe(1);
        _s.Split("SELECT 1 AS GOAL\nGOTO x").Count.ShouldBe(1);
    }

    [Fact]
    public void Go_with_count_repeats_batch_and_empty_or_comment_only_batches_are_skipped()
    {
        _s.Split("SELECT 1\nGO 3").Count.ShouldBe(3);
        _s.Split("GO\n-- nothing\nGO\n").ShouldBeEmpty();
    }

    [Fact]
    public void Statement_text_is_not_altered()
    {
        _s.Split("  SELECT   1 ;  -- c\nGO")[0].Text.ShouldBe("  SELECT   1 ;  -- c");
    }
}

public class ExecutionEndToEndTests
{
    private sealed class Rig : IAsyncDisposable
    {
        public QueryCancellationService Cancel { get; } = new();
        public ISqlExecutor Exec { get; }
        public ISqlSession Session { get; private set; } = null!;
        private readonly SqlServerSessionManager _mgr = new(new SqlServerConnectionStringFactory(), [new WindowsAuthenticationProvider()]);

        public Rig() => Exec = new SqlExecutor(new ScriptSplitter(), new RowLimitPolicy(), new TruncationPlanner(),
            new SqlErrorTranslator(), new ExecutionStatisticsCollector(), Cancel);

        public static async Task<Rig> StartAsync()
        {
            TestDatabase.RequireAvailable();
            var r = new Rig();
            r.Session = await r._mgr.CreateSessionAsync(new ConnectionProfile
            {
                Id = ProfileId.New(), Name = "x", Server = TestDatabase.Server, Database = TestDatabase.Database,
                TrustServerCertificate = true, Encrypt = false, ConnectTimeoutSeconds = 5
            });
            return r;
        }

        public Task<ExecutionResult> Run(string sql, RowLimit? limit = null, ScriptErrorBehavior onErr = ScriptErrorBehavior.Stop, CancellationToken ct = default) =>
            Exec.ExecuteAsync(Session, new ExecutionRequest(sql, ExecutionScope.AllText, limit ?? RowLimit.Unlimited, onErr), null, ct);

        public ValueTask DisposeAsync() => _mgr.CloseSessionAsync(Session.Id) is var t && t.IsCompleted ? ValueTask.CompletedTask : new ValueTask(t);
    }

    [Fact]
    public async Task Select_returns_columns_rows_nulls_and_duration()
    {
        await using var r = await Rig.StartAsync();
        var res = await r.Run("SELECT 1 AS a, CAST(NULL AS NVARCHAR(5)) AS b, N'x' AS c");
        var rs = res.ResultSets.Single();
        rs.Columns.Select(c => c.Name).ShouldBe(["a", "b", "c"]);
        rs.Rows.GetValue(0, 0).ShouldBe(1);
        rs.Rows.GetValue(0, 1).ShouldBeNull();
        rs.Rows.GetValue(0, 2).ShouldBe("x");
        res.Statistics.TotalDuration.ShouldBeGreaterThan(TimeSpan.Zero);
        res.Outcomes.Single().Succeeded.ShouldBeTrue();
        res.Outcomes.Single().Duration.ShouldBeGreaterThan(TimeSpan.Zero);
    }

    [Fact]
    public async Task Dml_reports_affected_rows_and_proc_and_multiple_statements_work()
    {
        using var t = new TempTable();
        var proc = "proc_" + Guid.NewGuid().ToString("N")[..8];
        TestDatabase.Exec($"CREATE PROCEDURE {proc} @n INT AS SELECT @n * 2 AS doubled");
        try
        {
            await using var r = await Rig.StartAsync();
            (await r.Run($"INSERT {t}(name,qty) VALUES ('a',1),('b',2),('c',3)")).Outcomes.Single().AffectedRows.ShouldBe(3);
            (await r.Run($"UPDATE {t} SET qty = 9 WHERE qty > 1")).Outcomes.Single().AffectedRows.ShouldBe(2);
            var del = await r.Run($"DELETE {t} WHERE name = 'a'");
            del.Outcomes.Single().AffectedRows.ShouldBe(1);
            del.Messages.ShouldContain(m => m.Text == "(1 row affected)");

            var proced = await r.Run($"EXEC {proc} @n = 21");
            proced.ResultSets.Single().Rows.GetValue(0, 0).ShouldBe(42);

            var multi = await r.Run($"SELECT 1; SELECT 2; INSERT {t}(name) VALUES ('z'); SELECT COUNT(*) FROM {t}");
            multi.ResultSets.Count.ShouldBe(3);
            multi.ResultSets[2].Rows.GetValue(0, 0).ShouldBe(3);
        }
        finally { TestDatabase.Exec($"DROP PROCEDURE IF EXISTS {proc}"); }
    }

    [Fact]
    public async Task Go_script_runs_each_batch_and_error_stops_or_continues()
    {
        await using var r = await Rig.StartAsync();
        var script = "SELECT 1 AS a\nGO\nSELECT * FROM no_such_table_xyz\nGO\nSELECT 3 AS c";

        var stop = await r.Run(script);
        stop.Outcomes.Select(o => o.Succeeded).ShouldBe([true, false]);
        stop.ResultSets.Count.ShouldBe(1);
        var err = stop.Messages.Single(m => m.Severity == MessageSeverity.Error);
        err.ErrorNumber.ShouldBe(208);
        err.BatchIndex.ShouldBe(1);

        var cont = await r.Run(script, onErr: ScriptErrorBehavior.Continue);
        cont.Outcomes.Select(o => o.Succeeded).ShouldBe([true, false, true]);
        cont.ResultSets.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Print_messages_are_captured_and_empty_result_has_columns_but_no_rows()
    {
        using var t = new TempTable();
        await using var r = await Rig.StartAsync();
        var res = await r.Run($"PRINT 'hello'; SELECT * FROM {t}");
        res.Messages.ShouldContain(m => m.Text == "hello" && m.Severity == MessageSeverity.Info);
        var rs = res.ResultSets.Single();
        rs.Rows.RowCount.ShouldBe(0);
        rs.Columns.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Row_limit_truncates_without_rewriting_sql_and_unlimited_returns_everything()
    {
        await using var r = await Rig.StartAsync();
        const string sql = "SELECT TOP (5000) n = ROW_NUMBER() OVER (ORDER BY (SELECT 1)) FROM sys.all_objects a CROSS JOIN sys.all_objects b";

        var limited = await r.Run(sql, RowLimit.Rows100);
        limited.ResultSets.Single().Rows.RowCount.ShouldBe(100);
        limited.ResultSets.Single().IsTruncated.ShouldBeTrue();
        limited.Outcomes.Single().AffectedRows.ShouldBeNull();
        limited.Messages.ShouldNotContain(m => m.Text.Contains("affected"));
        var all = await r.Run(sql);
        all.ResultSets.Single().Rows.RowCount.ShouldBe(5000);
        all.ResultSets.Single().IsTruncated.ShouldBeFalse();

        var exact = await r.Run("SELECT 1 UNION ALL SELECT 2", new RowLimit(RowLimitKind.Fixed, 2));
        exact.ResultSets.Single().IsTruncated.ShouldBeFalse();
    }

    [Fact]
    public async Task Large_result_set_is_returned_completely_with_correct_values_and_stats()
    {
        await using var r = await Rig.StartAsync();
        const int n = 250_000;
        var res = await r.Run($"SELECT TOP ({n}) id = ROW_NUMBER() OVER (ORDER BY (SELECT 1)), s = CASE WHEN ROW_NUMBER() OVER (ORDER BY (SELECT 1)) % 10 = 0 THEN NULL ELSE 'x' END FROM sys.all_objects a CROSS JOIN sys.all_objects b CROSS JOIN sys.all_objects c");
        var rs = res.ResultSets.Single();
        rs.Rows.RowCount.ShouldBe(n);
        Convert.ToInt64(rs.Rows.GetValue(0, 0)).ShouldBe(1);
        Convert.ToInt64(rs.Rows.GetValue(n - 1, 0)).ShouldBe(n);
        rs.Rows.GetValue(9, 1).ShouldBeNull(); // every 10th row is NULL
        rs.Rows.GetValue(0, 1).ShouldBe("x");
        res.Statistics.RowsReturned.ShouldBe(n);
    }

    [Fact]
    public async Task Truncation_in_a_multi_statement_batch_does_not_skip_later_statements()
    {
        using var t = new TempTable();
        await using var r = await Rig.StartAsync();
        var res = await r.Run($"SELECT TOP (500) a.object_id FROM sys.all_objects a CROSS JOIN sys.all_objects b; INSERT {t}(name) VALUES ('after'); SELECT 7", RowLimit.Rows100);
        res.ResultSets[0].IsTruncated.ShouldBeTrue();
        res.ResultSets.Last().Rows.GetValue(0, 0).ShouldBe(7);
        TempTable.Count(t.Name).ShouldBe(1);
    }

    [Fact]
    public async Task Long_running_query_can_be_cancelled_and_session_remains_usable()
    {
        await using var r = await Rig.StartAsync();
        var run = r.Run("WAITFOR DELAY '00:00:30'; SELECT 1");
        await Task.Delay(500);
        r.Cancel.IsRunning(r.Session.Id).ShouldBeTrue();
        (await r.Cancel.CancelAsync(r.Session.Id)).ShouldBe(CancelOutcome.CancelRequested);

        var res = await run.WaitAsync(TimeSpan.FromSeconds(10));
        res.WasCancelled.ShouldBeTrue();
        r.Cancel.IsRunning(r.Session.Id).ShouldBeFalse();
        (await r.Cancel.CancelAsync(r.Session.Id)).ShouldBe(CancelOutcome.NotRunning);
        (await r.Run("SELECT 5")).ResultSets.Single().Rows.GetValue(0, 0).ShouldBe(5);
    }

    [Fact]
    public async Task Cancellation_token_also_cancels()
    {
        await using var r = await Rig.StartAsync();
        using var cts = new CancellationTokenSource(400);
        var res = await r.Run("WAITFOR DELAY '00:00:30'", ct: cts.Token).WaitAsync(TimeSpan.FromSeconds(10));
        res.WasCancelled.ShouldBeTrue();
    }
}
