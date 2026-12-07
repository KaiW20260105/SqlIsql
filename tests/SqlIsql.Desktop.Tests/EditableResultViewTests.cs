using System.Windows;
using System.Windows.Threading;
using SqlIsql.Connections;
using SqlIsql.Execution;
using SqlIsql.GridEngine;
using SqlIsql.Testing;
using SqlIsql.Transactions;
using Shouldly;

namespace SqlIsql.Desktop.Tests;

public class EditableResultViewTests
{
    private static Task RunSta(Func<Task> body)
    {
        var tcs = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            var d = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(d));
            d.InvokeAsync(async () =>
            {
                try { await body(); tcs.SetResult(); }
                catch (Exception ex) { tcs.SetException(ex); }
                finally { d.InvokeShutdown(); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    [Fact]
    public void ValueParser_converts_typed_text()
    {
        ValueParser.Parse(new ColumnMetadata(0, "c", "int", true, false, false, false), "42").ShouldBe(42);
        ValueParser.Parse(new ColumnMetadata(0, "c", "bit", true, false, false, false), "true").ShouldBe(true);
        ValueParser.Parse(new ColumnMetadata(0, "c", "decimal(10,2)", true, false, false, false), "3.5").ShouldBe(3.5m);
    }

    [Fact]
    public void ValueParser_handles_null_empty_and_bad_input()
    {
        var nullable = new ColumnMetadata(0, "n", "int", true, false, false, false);
        var required = new ColumnMetadata(1, "r", "int", false, false, false, false);
        var text = new ColumnMetadata(2, "t", "nvarchar(50)", true, false, false, false);
        ValueParser.Parse(nullable, "").ShouldBeNull();
        ValueParser.Parse(nullable, "NULL").ShouldBeNull();
        Should.Throw<FormatException>(() => ValueParser.Parse(required, ""));
        Should.Throw<FormatException>(() => ValueParser.Parse(nullable, "abc"));
        ValueParser.Parse(text, "").ShouldBe("");
    }

    [Fact]
    public async Task Grid_edits_insert_and_delete_are_applied_but_never_committed_and_roll_back()
    {
        TestDatabase.RequireAvailable();
        using var table = new TempTable(seed: "INSERT {t}(name,qty) VALUES ('a',1),('b',2),('c',3),('d',NULL)");
        var auth = new IAuthenticationProvider[] { new WindowsAuthenticationProvider() };
        var factory = new SqlServerConnectionStringFactory();
        var mgr = new SqlServerSessionManager(factory, auth);
        var tx = new TransactionManager(new SessionTransactionFactory(new TransactionStateProbe()));
        var profile = new ConnectionProfile
        {
            Id = ProfileId.New(), Name = "ui", Server = TestDatabase.Server, Database = TestDatabase.Database,
            Authentication = AuthenticationMode.WindowsIntegrated, TrustServerCertificate = true, Encrypt = false, ConnectTimeoutSeconds = 5
        };
        var session = await mgr.CreateSessionAsync(profile);
        try
        {
            var coordinator = new TransactionLifecycleCoordinator(tx, new TransactionStatementAnalyzer(), new CloseGuard(tx, new NoPrompt()));
            await coordinator.OnSessionOpenedAsync(session);
            var exec = new SqlExecutor(new ScriptSplitter(), new RowLimitPolicy(), new TruncationPlanner(), new SqlErrorTranslator(),
                new ExecutionStatisticsCollector(), new QueryCancellationService());
            var sql = $"SELECT * FROM {table.Name}";
            var result = await exec.ExecuteAsync(session, new ExecutionRequest(sql, ExecutionScope.AllText, RowLimit.Unlimited, ScriptErrorBehavior.Stop), null, CancellationToken.None);
            await coordinator.OnBatchCompletedAsync(session, sql);
            var rs = result.ResultSets[0];

            await RunSta(async () =>
            {
                var sb = new StatementBuilder();
                var ctx = new GridContext(session,
                    () => new GridEditService(new EditabilityAnalyzer(new AuxiliaryConnectionProvider(factory, auth)), sb,
                        new ApplyCoordinator(new SavepointService(), new ConcurrencyClassifier()), new BulkUpdatePreviewBuilder(sb)),
                    () => tx.Find(session.Id)!.RefreshAsync(), () => false, _ => { }, new Window());
                var view = new EditableResultView(rs, ctx);
                await view.Ready;
                view.StatusText.ShouldStartWith("Editable");

                var name = rs.Columns.First(c => c.Name == "name").Ordinal;
                view.CommitCellForTest(1, name, "B2");
                await view.InsertRowsForTestAsync(1);
                var newKey = view.Changes!.PendingRowKeys.Max();
                view.CommitCellForTest(newKey, name, "zz");
                view.Changes!.MarkForDelete([0]);

                view.Table.Select("[__state] = 'Modified'").Length.ShouldBe(1);
                view.Table.Select("[__state] = 'New'").Length.ShouldBe(1);
                view.Table.Select("[__state] = 'PendingDelete'").Length.ShouldBe(1);

                var applied = await view.ApplyCoreAsync();
                applied!.Succeeded.ShouldBeTrue();
                view.Table.Select("[__state] = 'Applied'").Length.ShouldBe(1);
                view.Table.Rows.Count.ShouldBe(4); // 4 original - 1 deleted + 1 new
                view.HasUnsavedEdits.ShouldBeFalse();
            });

            // Applied inside the transaction, invisible to others (nothing committed).
            TestDatabase.Scalar<long>($"SELECT COUNT_BIG(*) FROM {table.Name} WITH (READPAST) WHERE name='B2'").ShouldBe(0);
            tx.Find(session.Id)!.State.IsPending.ShouldBeTrue();

            await tx.Find(session.Id)!.RollbackAllAsync();
            TestDatabase.Scalar<long>($"SELECT COUNT_BIG(*) FROM {table.Name} WHERE name IN ('a','b','c','d')").ShouldBe(4);
            TestDatabase.Scalar<long>($"SELECT COUNT_BIG(*) FROM {table.Name} WHERE name IN ('B2','zz')").ShouldBe(0);
        }
        finally
        {
            await mgr.CloseSessionAsync(session.Id);
        }
    }

    private sealed class NoPrompt : ICloseConfirmationPrompt
    {
        public Task<CloseDecision> AskUnsavedGridEditsAsync(int c, CancellationToken ct = default) => Task.FromResult(CloseDecision.Cancel);
        public Task<CloseDecision> AskUncommittedTransactionAsync(SessionTransactionState s, CancellationToken ct = default) => Task.FromResult(CloseDecision.Cancel);
    }
}
