using Microsoft.Data.SqlClient;
using Shouldly;
using SqlIsql.Connections;
using SqlIsql.Execution;
using SqlIsql.Testing;
using SqlIsql.Transactions;

namespace SqlIsql.Transactions.Tests;

/// <summary>Executor + transaction components wired together against the private LocalDB test instance only.</summary>
public sealed class Harness : IAsyncDisposable
{
    public SqlServerSessionManager Sessions { get; } = new(new SqlServerConnectionStringFactory(), [new WindowsAuthenticationProvider()]);
    public QueryCancellationService Cancellation { get; } = new();
    public TransactionManager Transactions { get; } = new(new SessionTransactionFactory(new TransactionStateProbe()));
    public ISqlExecutor Executor { get; }
    public TransactionStatementAnalyzer Analyzer { get; } = new();
    public ITransactionLifecycleCoordinator Coordinator { get; }
    public ScriptedPrompt Prompt { get; } = new();

    public Harness()
    {
        Executor = new SqlExecutor(new ScriptSplitter(), new RowLimitPolicy(), new TruncationPlanner(), new SqlErrorTranslator(),
            new ExecutionStatisticsCollector(), Cancellation);
        Coordinator = new TransactionLifecycleCoordinator(Transactions, Analyzer, new CloseGuard(Transactions, Prompt));
    }

    public static ConnectionProfile Profile() => new()
    {
        Id = ProfileId.New(), Name = "e2e", Server = TestDatabase.Server, Database = TestDatabase.Database,
        Authentication = AuthenticationMode.WindowsIntegrated, TrustServerCertificate = true, Encrypt = false, ConnectTimeoutSeconds = 5
    };

    public async Task<Tab> OpenTabAsync()
    {
        var s = await Sessions.CreateSessionAsync(Profile());
        await Coordinator.OnSessionOpenedAsync(s);
        return new Tab(this, s);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var s in Sessions.Sessions.ToArray()) await Sessions.CloseSessionAsync(s.Id);
    }

    public sealed class ScriptedPrompt : ICloseConfirmationPrompt
    {
        public CloseDecision Next { get; set; } = CloseDecision.Cancel;
        public int Asked { get; private set; }
        public Task<CloseDecision> AskUnsavedGridEditsAsync(int editCount, CancellationToken ct = default) { Asked++; return Task.FromResult(Next); }
        public Task<CloseDecision> AskUncommittedTransactionAsync(SessionTransactionState state, CancellationToken ct = default) { Asked++; return Task.FromResult(Next); }
    }

    public sealed class Tab(Harness h, ISqlSession session)
    {
        public ISqlSession Session { get; } = session;
        public ISessionTransaction Tx => h.Transactions.Find(Session.Id)!;

        public async Task<ExecutionResult> RunAsync(string sql, RowLimit? limit = null, ScriptErrorBehavior onError = ScriptErrorBehavior.Stop, CancellationToken ct = default)
        {
            var r = await h.Executor.ExecuteAsync(Session, new ExecutionRequest(sql, ExecutionScope.AllText, limit ?? RowLimit.Unlimited, onError), null, ct);
            await h.Coordinator.OnBatchCompletedAsync(Session, sql);
            return r;
        }

        public async Task<long> CountAsync(string table, string where = "1=1")
        {
            var r = await RunAsync($"SELECT COUNT_BIG(*) FROM {table} WHERE {where}");
            return Convert.ToInt64(r.ResultSets[0].Rows.GetValue(0, 0));
        }

        public async Task<object?> ScalarAsync(string sql)
        {
            var r = await RunAsync(sql);
            return r.ResultSets[0].Rows.GetValue(0, 0);
        }
    }
}