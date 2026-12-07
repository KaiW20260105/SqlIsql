using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using SqlIsql.Connections;
using SqlIsql.Execution;

namespace SqlIsql.Transactions;

/// <summary>Reads server-truth transaction state on the session's own connection.</summary>
public sealed class TransactionStateProbe : ITransactionStateProbe
{
    public async Task<SessionTransactionState> ProbeAsync(ISqlSession session, CancellationToken cancellationToken = default)
    {
        if (session.Health is SessionHealth.Lost or SessionHealth.Disconnected)
            return new SessionTransactionState(TransactionStatus.Lost, 0, 0, false, ChangeEvidence.Unknown, DateTimeOffset.UtcNow);

        var connection = session.UnderlyingConnection;
        int tranCount, xact;
        bool implicitOn;
        await using (var cmd = new SqlCommand("SELECT @@TRANCOUNT, CAST(XACT_STATE() AS int), CAST(@@OPTIONS & 2 AS int)", connection))
        await using (var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            await r.ReadAsync(cancellationToken).ConfigureAwait(false);
            tranCount = r.GetInt32(0);
            xact = r.GetInt32(1);
            implicitOn = r.GetInt32(2) != 0;
        }

        // Evidence is read only when a transaction is already open: a table/DMV read must never start one.
        var evidence = ChangeEvidence.Unknown;
        if (tranCount > 0 && xact != -1)
            evidence = await ReadEvidenceAsync(connection, cancellationToken).ConfigureAwait(false);

        var status = tranCount == 0
            ? TransactionStatus.None
            : xact == -1
                ? TransactionStatus.RollbackRequired
                : evidence switch
                {
                    ChangeEvidence.HasChanges => TransactionStatus.OpenWithChanges,
                    ChangeEvidence.NoChanges => TransactionStatus.OpenReadOnly,
                    _ => TransactionStatus.OpenUnknown
                };
        return new SessionTransactionState(status, tranCount, xact, implicitOn, evidence, DateTimeOffset.UtcNow);
    }

    private static async Task<ChangeEvidence> ReadEvidenceAsync(SqlConnection connection, CancellationToken ct)
    {
        try
        {
            await using var cmd = new SqlCommand(
                "SELECT ISNULL(SUM(CAST(d.database_transaction_log_record_count AS bigint)), 0) " +
                "FROM sys.dm_tran_current_transaction c JOIN sys.dm_tran_database_transactions d ON d.transaction_id = c.transaction_id", connection);
            var v = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
            return v > 0 ? ChangeEvidence.HasChanges : ChangeEvidence.NoChanges;
        }
        catch (SqlException)
        {
            return ChangeEvidence.Unknown; // typically missing VIEW SERVER STATE
        }
    }
}

public sealed class SessionTransaction(ISqlSession session, ITransactionStateProbe probe) : ISessionTransaction
{
    private SessionTransactionState _state = new(TransactionStatus.Unknown, 0, 0, false, ChangeEvidence.Unknown, DateTimeOffset.UtcNow);

    public SessionId SessionId => session.Id;
    public SessionTransactionState State => _state;
    public event EventHandler<TransactionStateChangedEventArgs>? StateChanged;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using (var cmd = new SqlCommand("SET IMPLICIT_TRANSACTIONS ON", session.UnderlyingConnection))
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        if (!_state.ImplicitTransactionsOn)
            throw new InvalidOperationException("Manual-commit mode (IMPLICIT_TRANSACTIONS) could not be enabled on this session; the session is not usable.");
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        SessionTransactionState next;
        try
        {
            next = await probe.ProbeAsync(session, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            await session.CheckAsync(CancellationToken.None).ConfigureAwait(false);
            next = new SessionTransactionState(TransactionStatus.Lost, 0, 0, false, ChangeEvidence.Unknown, DateTimeOffset.UtcNow);
        }
        Publish(next);
    }

    public async Task CommitAllAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync("WHILE @@TRANCOUNT > 0 COMMIT TRAN;", cancellationToken).ConfigureAwait(false);
    }

    public async Task RollbackAllAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync("IF @@TRANCOUNT > 0 ROLLBACK TRAN;", cancellationToken).ConfigureAwait(false);
    }

    public void MarkLost() =>
        Publish(new SessionTransactionState(TransactionStatus.Lost, 0, 0, false, ChangeEvidence.Unknown, DateTimeOffset.UtcNow));

    private async Task RunAsync(string sql, CancellationToken ct)
    {
        try
        {
            await using var cmd = new SqlCommand(sql, session.UnderlyingConnection);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private void Publish(SessionTransactionState next)
    {
        var previous = _state;
        _state = next;
        if (previous.Status != next.Status || previous.TranCount != next.TranCount || previous.XactState != next.XactState
            || previous.ImplicitTransactionsOn != next.ImplicitTransactionsOn || previous.Evidence != next.Evidence)
            StateChanged?.Invoke(this, new TransactionStateChangedEventArgs(SessionId, previous, next));
    }
}

public sealed class SessionTransactionFactory(ITransactionStateProbe probe) : ISessionTransactionFactory
{
    public ISessionTransaction Create(ISqlSession session) => new SessionTransaction(session, probe);
}

public sealed class TransactionManager(ISessionTransactionFactory factory) : ITransactionManager
{
    private readonly ConcurrentDictionary<SessionId, ISessionTransaction> _items = new();

    public IReadOnlyCollection<ISessionTransaction> All => _items.Values.ToArray();
    public ISessionTransaction GetOrCreate(ISqlSession session) => _items.GetOrAdd(session.Id, _ => factory.Create(session));
    public ISessionTransaction? Find(SessionId sessionId) => _items.GetValueOrDefault(sessionId);
    public void Remove(SessionId sessionId) => _items.TryRemove(sessionId, out _);
}

public sealed class PendingTransactionDetector(ITransactionManager manager) : IPendingTransactionDetector
{
    public bool HasPendingWork(SessionId sessionId) => manager.Find(sessionId)?.State.IsPending ?? false;

    public IReadOnlyList<SessionId> SessionsWithPendingWork() =>
        manager.All.Where(t => t.State.IsPending).Select(t => t.SessionId).ToList();
}

public sealed class TransactionStatementAnalyzer : ITransactionStatementAnalyzer
{
    private static readonly Regex Token = new(@"@?[A-Za-z_#][A-Za-z0-9_#$@]*|[;]", RegexOptions.Compiled);

    public IReadOnlyList<TransactionStatementInfo> Analyze(string sql)
    {
        var result = new List<TransactionStatementInfo>();
        if (string.IsNullOrWhiteSpace(sql)) return result;
        var tokens = Token.Matches(SqlTextScanner.StripCommentsAndLiterals(sql)).Select(m => m.Value).ToList();

        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i].ToUpperInvariant();
            string? Next(int offset) => i + offset < tokens.Count ? tokens[i + offset] : null;
            bool IsTran(string? s) => s is not null && (s.Equals("TRAN", StringComparison.OrdinalIgnoreCase) || s.Equals("TRANSACTION", StringComparison.OrdinalIgnoreCase));
            string? Name(string? s) => s is null or ";" || s.Equals("WITH", StringComparison.OrdinalIgnoreCase) ? null : s;

            switch (t)
            {
                case "COMMIT":
                {
                    var nameAt = IsTran(Next(1)) ? 2 : Next(1)?.Equals("WORK", StringComparison.OrdinalIgnoreCase) == true ? 2 : 1;
                    result.Add(new(TransactionStatementKind.Commit, nameAt == 1 ? null : Name(Next(nameAt)), false));
                    break;
                }
                case "ROLLBACK":
                {
                    var nameAt = IsTran(Next(1)) ? 2 : Next(1)?.Equals("WORK", StringComparison.OrdinalIgnoreCase) == true ? 2 : 1;
                    var name = nameAt == 1 ? null : Name(Next(nameAt));
                    result.Add(new(TransactionStatementKind.Rollback, name, name is not null));
                    break;
                }
                case "BEGIN" when IsTran(Next(1)):
                    result.Add(new(TransactionStatementKind.BeginTransaction, Name(Next(2)), false));
                    break;
                case "SAVE" when IsTran(Next(1)):
                    result.Add(new(TransactionStatementKind.SaveTransaction, Name(Next(2)), false));
                    break;
                case "SET" when Next(1)?.Equals("IMPLICIT_TRANSACTIONS", StringComparison.OrdinalIgnoreCase) == true
                                && Next(2)?.Equals("OFF", StringComparison.OrdinalIgnoreCase) == true:
                    result.Add(new(TransactionStatementKind.SetImplicitTransactionsOff, null, false));
                    break;
            }
        }
        return result;
    }
}

public sealed class SavepointService : ISavepointService
{
    private static long _counter;

    public string NewSavepointName() => "sqlisql_sp_" + Interlocked.Increment(ref _counter);

    public async Task SaveAsync(ISqlSession session, string name, CancellationToken cancellationToken = default)
    {
        await using var cmd = new SqlCommand($"IF @@TRANCOUNT = 0 BEGIN TRAN; SAVE TRAN {Quote(name)};", session.UnderlyingConnection);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RollbackToAsync(ISqlSession session, string name, CancellationToken cancellationToken = default)
    {
        await using var cmd = new SqlCommand($"ROLLBACK TRAN {Quote(name)};", session.UnderlyingConnection);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string Quote(string name)
    {
        if (!Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$")) throw new ArgumentException("Invalid savepoint name.", nameof(name));
        return name;
    }
}

public sealed class CloseGuard(ITransactionManager manager, ICloseConfirmationPrompt prompt) : ICloseGuard
{
    public async Task<bool> CanCloseAsync(SessionId sessionId, IUnsavedEditsSource? edits, CancellationToken cancellationToken = default)
    {
        if (edits is { HasUnsavedEdits: true })
        {
            switch (await prompt.AskUnsavedGridEditsAsync(edits.UnsavedEditCount, cancellationToken).ConfigureAwait(false))
            {
                case CloseDecision.ApplyGridEdits: await edits.ApplyAsync(cancellationToken).ConfigureAwait(false); break;
                case CloseDecision.DiscardGridEdits: edits.Discard(); break;
                default: return false;
            }
        }

        var tx = manager.Find(sessionId);
        if (tx is null) return true;
        await tx.RefreshAsync(cancellationToken).ConfigureAwait(false);
        if (!tx.State.IsPending) return true;

        var decision = await prompt.AskUncommittedTransactionAsync(tx.State, cancellationToken).ConfigureAwait(false);
        var lost = tx.State.Status == TransactionStatus.Lost;
        switch (decision)
        {
            case CloseDecision.Commit when !lost && tx.State.Status != TransactionStatus.RollbackRequired:
                await tx.CommitAllAsync(cancellationToken).ConfigureAwait(false);
                return true;
            case CloseDecision.Rollback:
                if (!lost) await tx.RollbackAllAsync(cancellationToken).ConfigureAwait(false);
                return true;
            default:
                return false;
        }
    }
}

public sealed class TransactionLifecycleCoordinator(
    ITransactionManager manager,
    ITransactionStatementAnalyzer analyzer,
    ICloseGuard closeGuard) : ITransactionLifecycleCoordinator
{
    public async Task OnSessionOpenedAsync(ISqlSession session, CancellationToken cancellationToken = default) =>
        await manager.GetOrCreate(session).InitializeAsync(cancellationToken).ConfigureAwait(false);

    public async Task OnBatchCompletedAsync(ISqlSession session, string executedSql, CancellationToken cancellationToken = default)
    {
        // The probe re-reads @@OPTIONS, so a user-issued SET IMPLICIT_TRANSACTIONS OFF is surfaced (never silently re-enabled).
        _ = analyzer.Analyze(executedSql);
        await manager.GetOrCreate(session).RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task OnSessionLostAsync(SessionId sessionId, CancellationToken cancellationToken = default)
    {
        manager.Find(sessionId)?.MarkLost();
        return Task.CompletedTask;
    }

    public async Task<bool> OnTabClosingAsync(SessionId sessionId, IUnsavedEditsSource? edits, CancellationToken cancellationToken = default)
    {
        if (!await closeGuard.CanCloseAsync(sessionId, edits, cancellationToken).ConfigureAwait(false)) return false;
        manager.Remove(sessionId);
        return true;
    }

    public async Task<bool> OnApplicationExitingAsync(CancellationToken cancellationToken = default)
    {
        foreach (var tx in manager.All)
            if (!await closeGuard.CanCloseAsync(tx.SessionId, null, cancellationToken).ConfigureAwait(false))
                return false;
        return true;
    }
}

/// <summary>Placeholder prompt; the real dialog lives in Desktop. Defaults to Cancel so nothing is ever committed silently.</summary>
public sealed class NotImplementedCloseConfirmationPrompt : ICloseConfirmationPrompt
{
    public Task<CloseDecision> AskUnsavedGridEditsAsync(int editCount, CancellationToken cancellationToken = default) => Task.FromResult(CloseDecision.Cancel);
    public Task<CloseDecision> AskUncommittedTransactionAsync(SessionTransactionState state, CancellationToken cancellationToken = default) => Task.FromResult(CloseDecision.Cancel);
}
