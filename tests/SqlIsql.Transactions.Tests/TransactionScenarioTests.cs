using Microsoft.Data.SqlClient;
using Shouldly;
using SqlIsql.Execution;
using SqlIsql.Testing;
using SqlIsql.Transactions;

namespace SqlIsql.Transactions.Tests;

/// <summary>Task 4: transaction scenarios A–F (DML must never auto-commit).</summary>
public class TransactionScenarioTests
{
    [Fact]
    public async Task A_dml_is_visible_in_session_and_rollback_undoes_everything()
    {
        using var t = new TempTable(seed: "INSERT {t}(name,qty) VALUES ('keep',1),('gone',2)");
        await using var h = new Harness();
        var tab = await h.OpenTabAsync();

        await tab.RunAsync($"INSERT {t}(name,qty) VALUES ('new',3)");
        await tab.RunAsync($"UPDATE {t} SET qty = 99 WHERE name = 'keep'");
        await tab.RunAsync($"DELETE {t} WHERE name = 'gone'");

        (await tab.CountAsync(t.Name)).ShouldBe(2);                       // keep + new
        (await tab.CountAsync(t.Name, "name='keep' AND qty=99")).ShouldBe(1);
        tab.Tx.State.Status.ShouldNotBe(TransactionStatus.None);
        tab.Tx.State.IsPending.ShouldBeTrue();

        await tab.Tx.RollbackAllAsync();

        tab.Tx.State.TranCount.ShouldBe(0);
        TempTable.Count(t.Name).ShouldBe(2);
        TempTable.Count(t.Name, "name='gone'").ShouldBe(1);
        TempTable.Count(t.Name, "name='keep' AND qty=1").ShouldBe(1);
        TempTable.Count(t.Name, "name='new'").ShouldBe(0);
    }

    [Fact]
    public async Task B_commit_makes_changes_visible_to_a_separate_connection()
    {
        using var t = new TempTable();
        await using var h = new Harness();
        var tab = await h.OpenTabAsync();
        await tab.RunAsync($"INSERT {t}(name,qty) VALUES ('a',1),('b',2)");
        await tab.RunAsync($"UPDATE {t} SET qty = 50 WHERE name='a'");

        await tab.Tx.CommitAllAsync();

        tab.Tx.State.TranCount.ShouldBe(0);
        TempTable.Count(t.Name).ShouldBe(2);
        TempTable.Count(t.Name, "name='a' AND qty=50").ShouldBe(1);
    }

    [Fact]
    public async Task C_commit_and_rollback_typed_in_the_editor_work_and_leave_manual_mode_on()
    {
        using var t = new TempTable();
        await using var h = new Harness();
        var tab = await h.OpenTabAsync();

        await tab.RunAsync($"INSERT {t}(name) VALUES ('c1')");
        await tab.RunAsync("COMMIT");
        tab.Tx.State.TranCount.ShouldBe(0);
        TempTable.Count(t.Name, "name='c1'").ShouldBe(1);

        await tab.RunAsync($"INSERT {t}(name) VALUES ('c2')");
        await tab.RunAsync("ROLLBACK");
        tab.Tx.State.TranCount.ShouldBe(0);
        TempTable.Count(t.Name, "name='c2'").ShouldBe(0);
        TempTable.Count(t.Name, "name='c1'").ShouldBe(1);

        // Next DML after a COMMIT/ROLLBACK must start a new transaction (still manual-commit).
        await tab.RunAsync($"INSERT {t}(name) VALUES ('c3')");
        tab.Tx.State.IsPending.ShouldBeTrue();
        tab.Tx.State.ImplicitTransactionsOn.ShouldBeTrue();
        await tab.Tx.RollbackAllAsync();
        TempTable.Count(t.Name, "name='c3'").ShouldBe(0);
    }

    [Fact]
    public async Task D_connections_are_isolated_and_transaction_state_is_independent()
    {
        using var t = new TempTable(seed: "INSERT {t}(name,qty) VALUES ('base',1)");
        await using var h = new Harness();
        var a = await h.OpenTabAsync();
        var b = await h.OpenTabAsync();

        await a.RunAsync($"INSERT {t}(name,qty) VALUES ('uncommitted',2)");

        // READ COMMITTED: B cannot read A's uncommitted row (it skips it with READPAST, blocks otherwise).
        (await b.CountAsync($"{t.Name} WITH (READPAST)", "1=1")).ShouldBe(1);
        var blocked = await b.RunAsync($"SET LOCK_TIMEOUT 300; SELECT COUNT(*) FROM {t.Name}");
        blocked.Messages.ShouldContain(m => m.ErrorNumber == 1222);
        await b.RunAsync("SET LOCK_TIMEOUT -1");

        a.Tx.State.IsPending.ShouldBeTrue();
        await b.Tx.RollbackAllAsync();
        b.Tx.State.TranCount.ShouldBe(0);
        a.Tx.State.IsPending.ShouldBeTrue();      // B ending its transaction did not touch A

        await a.Tx.CommitAllAsync();
        (await b.CountAsync(t.Name)).ShouldBe(2); // new read sees committed row
        a.Tx.State.TranCount.ShouldBe(0);
    }

    [Fact]
    public async Task E_closing_with_pending_work_warns_cancel_keeps_transaction_rollback_undoes()
    {
        using var t = new TempTable();
        await using var h = new Harness();
        var tab = await h.OpenTabAsync();
        await tab.RunAsync($"INSERT {t}(name) VALUES ('pending')");

        h.Prompt.Next = CloseDecision.Cancel;
        (await h.Coordinator.OnTabClosingAsync(tab.Session.Id, null)).ShouldBeFalse();
        h.Prompt.Asked.ShouldBe(1);
        await tab.Tx.RefreshAsync();
        tab.Tx.State.IsPending.ShouldBeTrue();
        (await tab.CountAsync(t.Name, "name='pending'")).ShouldBe(1);

        h.Prompt.Next = CloseDecision.Rollback;
        (await h.Coordinator.OnTabClosingAsync(tab.Session.Id, null)).ShouldBeTrue();
        h.Prompt.Asked.ShouldBe(2);
        TempTable.Count(t.Name).ShouldBe(0);
    }

    [Fact]
    public async Task E_closing_with_commit_choice_commits_and_clean_tab_closes_without_prompt()
    {
        using var t = new TempTable();
        await using var h = new Harness();
        var tab = await h.OpenTabAsync();
        await tab.RunAsync($"INSERT {t}(name) VALUES ('keepme')");
        h.Prompt.Next = CloseDecision.Commit;
        (await h.Coordinator.OnTabClosingAsync(tab.Session.Id, null)).ShouldBeTrue();
        TempTable.Count(t.Name, "name='keepme'").ShouldBe(1);

        var clean = await h.OpenTabAsync();
        (await h.Coordinator.OnTabClosingAsync(clean.Session.Id, null)).ShouldBeTrue();
        h.Prompt.Asked.ShouldBe(1);
    }

    [Fact]
    public async Task E_closing_the_session_without_commit_discards_changes_on_the_server()
    {
        using var t = new TempTable();
        await using var h = new Harness();
        var tab = await h.OpenTabAsync();
        await tab.RunAsync($"INSERT {t}(name) VALUES ('x')");
        await h.Sessions.CloseSessionAsync(tab.Session.Id);
        TempTable.Count(t.Name).ShouldBe(0);
    }

    [Fact]
    public async Task F_error_after_dml_leaves_transaction_accurate_and_commit_still_possible()
    {
        using var t = new TempTable();
        await using var h = new Harness();
        var tab = await h.OpenTabAsync();
        await tab.RunAsync($"INSERT {t}(name) VALUES ('before-error')");

        var bad = await tab.RunAsync("SELECT * FROM table_that_does_not_exist");
        bad.Messages.ShouldContain(m => m.Severity == MessageSeverity.Error && m.ErrorNumber == 208);
        bad.Outcomes.Single().Succeeded.ShouldBeFalse();

        tab.Tx.State.TranCount.ShouldBe(1);
        tab.Tx.State.XactState.ShouldBe(1);
        tab.Tx.State.IsPending.ShouldBeTrue();
        (await tab.ScalarAsync("SELECT @@TRANCOUNT")).ShouldBe(1);

        await tab.Tx.CommitAllAsync();
        TempTable.Count(t.Name, "name='before-error'").ShouldBe(1);
    }

    [Fact]
    public async Task F_doomed_transaction_is_rolled_back_by_server_and_status_reflects_it()
    {
        using var t = new TempTable("id INT PRIMARY KEY");
        TestDatabase.Exec($"INSERT {t.Name} VALUES (1)");
        await using var h = new Harness();
        var tab = await h.OpenTabAsync();
        await tab.RunAsync($"INSERT {t.Name} VALUES (2)");
        tab.Tx.State.IsPending.ShouldBeTrue();

        // SQL Server rolls an uncommittable (XACT_STATE = -1) transaction back at the end of the batch,
        // so the probe must report the real post-batch state instead of a stale "pending".
        var r = await tab.RunAsync($"SET XACT_ABORT ON; BEGIN TRY INSERT {t.Name} VALUES (1) END TRY BEGIN CATCH PRINT 'caught' END CATCH");
        r.Messages.ShouldContain(m => m.Text.Contains("Uncommittable"));
        tab.Tx.State.Status.ShouldBe(TransactionStatus.None);
        tab.Tx.State.TranCount.ShouldBe(0);
        TempTable.Count(t.Name).ShouldBe(1);   // row 2 was rolled back too
    }

    [Fact]
    public async Task F_rollback_required_state_blocks_commit_on_close()
    {
        await using var h = new Harness();
        var tab = await h.OpenTabAsync();
        var doomed = new SessionTransactionState(TransactionStatus.RollbackRequired, 1, -1, true, ChangeEvidence.Unknown, DateTimeOffset.UtcNow);
        var stub = new FixedProbe(doomed);
        var tx = new SessionTransaction(tab.Session, stub);
        var guard = new CloseGuard(new SingleTxManager(tx), h.Prompt);

        h.Prompt.Next = CloseDecision.Commit;
        (await guard.CanCloseAsync(tab.Session.Id, null)).ShouldBeFalse();
    }

    private sealed class FixedProbe(SessionTransactionState s) : ITransactionStateProbe
    {
        public Task<SessionTransactionState> ProbeAsync(SqlIsql.Connections.ISqlSession session, CancellationToken ct = default) => Task.FromResult(s);
    }

    private sealed class SingleTxManager(ISessionTransaction tx) : ITransactionManager
    {
        public IReadOnlyCollection<ISessionTransaction> All => [tx];
        public ISessionTransaction GetOrCreate(SqlIsql.Connections.ISqlSession session) => tx;
        public ISessionTransaction? Find(SqlIsql.Core.SessionId id) => tx;
        public void Remove(SqlIsql.Core.SessionId id) { }
    }
    [Fact]
    public async Task Disabling_manual_mode_in_a_script_is_detected_not_hidden()
    {
        await using var h = new Harness();
        var tab = await h.OpenTabAsync();
        h.Analyzer.Analyze("SET IMPLICIT_TRANSACTIONS OFF").Single().Kind.ShouldBe(TransactionStatementKind.SetImplicitTransactionsOff);
        await tab.RunAsync("SET IMPLICIT_TRANSACTIONS OFF");
        tab.Tx.State.ImplicitTransactionsOn.ShouldBeFalse();
    }

    [Fact]
    public void Statement_analyzer_ignores_comments_strings_and_try_blocks()
    {
        var a = new TransactionStatementAnalyzer();
        a.Analyze("-- COMMIT\nSELECT 'ROLLBACK'; /* COMMIT */ BEGIN TRY SELECT 1 END TRY BEGIN CATCH THROW END CATCH").ShouldBeEmpty();
        var kinds = a.Analyze("BEGIN TRAN t1; SAVE TRAN sp1; ROLLBACK TRAN sp1; COMMIT TRANSACTION; ROLLBACK").Select(x => (x.Kind, x.IsRollbackToSavepoint)).ToList();
        kinds.ShouldBe([
            (TransactionStatementKind.BeginTransaction, false), (TransactionStatementKind.SaveTransaction, false),
            (TransactionStatementKind.Rollback, true), (TransactionStatementKind.Commit, false), (TransactionStatementKind.Rollback, false)]);
    }
}
