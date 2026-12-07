using SqlIsql.Connections;

namespace SqlIsql.Transactions;

/// <summary>Reads @@TRANCOUNT, XACT_STATE(), the implicit-transactions option and change evidence from the server.</summary>
public interface ITransactionStateProbe
{
    Task<SessionTransactionState> ProbeAsync(ISqlSession session, CancellationToken cancellationToken = default);
}

/// <summary>Per-session transaction facade. Implicit-transactions mode is server-enforced; no SqlTransaction object is used.</summary>
public interface ISessionTransaction
{
    SessionId SessionId { get; }
    SessionTransactionState State { get; }
    event EventHandler<TransactionStateChangedEventArgs>? StateChanged;

    /// <summary>Applies SET IMPLICIT_TRANSACTIONS ON and verifies it.</summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);
    /// <summary>Re-reads state; call after every batch.</summary>
    Task RefreshAsync(CancellationToken cancellationToken = default);
    /// <summary>Commit all levels (loops until @@TRANCOUNT = 0).</summary>
    Task CommitAllAsync(CancellationToken cancellationToken = default);
    /// <summary>Roll back all levels.</summary>
    Task RollbackAllAsync(CancellationToken cancellationToken = default);
    /// <summary>Records that the connection was lost; the server has discarded any open transaction.</summary>
    void MarkLost();
}

public interface ISessionTransactionFactory
{
    ISessionTransaction Create(ISqlSession session);
}

public interface ITransactionManager
{
    ISessionTransaction GetOrCreate(ISqlSession session);
    ISessionTransaction? Find(SessionId sessionId);
    void Remove(SessionId sessionId);
    IReadOnlyCollection<ISessionTransaction> All { get; }
}

public interface IPendingTransactionDetector
{
    bool HasPendingWork(SessionId sessionId);
    IReadOnlyList<SessionId> SessionsWithPendingWork();
}

public interface ITransactionStatementAnalyzer
{
    IReadOnlyList<TransactionStatementInfo> Analyze(string sql);
}

public interface ISavepointService
{
    string NewSavepointName();
    Task SaveAsync(ISqlSession session, string name, CancellationToken cancellationToken = default);
    Task RollbackToAsync(ISqlSession session, string name, CancellationToken cancellationToken = default);
}

/// <summary>Source of unapplied grid edits for a tab (distinct from uncommitted DB changes).</summary>
public interface IUnsavedEditsSource
{
    SessionId SessionId { get; }
    bool HasUnsavedEdits { get; }
    int UnsavedEditCount { get; }
    Task ApplyAsync(CancellationToken cancellationToken = default);
    void Discard();
}

public interface ICloseConfirmationPrompt
{
    Task<CloseDecision> AskUnsavedGridEditsAsync(int editCount, CancellationToken cancellationToken = default);
    Task<CloseDecision> AskUncommittedTransactionAsync(SessionTransactionState state, CancellationToken cancellationToken = default);
}

/// <summary>Decides whether a tab/session/app may close; never commits silently (default is Cancel).</summary>
public interface ICloseGuard
{
    Task<bool> CanCloseAsync(SessionId sessionId, IUnsavedEditsSource? edits, CancellationToken cancellationToken = default);
}

/// <summary>Owns transaction lifecycle across tab open/close, connection loss and app exit.</summary>
public interface ITransactionLifecycleCoordinator
{
    Task OnSessionOpenedAsync(ISqlSession session, CancellationToken cancellationToken = default);
    Task OnBatchCompletedAsync(ISqlSession session, string executedSql, CancellationToken cancellationToken = default);
    Task OnSessionLostAsync(SessionId sessionId, CancellationToken cancellationToken = default);
    Task<bool> OnTabClosingAsync(SessionId sessionId, IUnsavedEditsSource? edits, CancellationToken cancellationToken = default);
    Task<bool> OnApplicationExitingAsync(CancellationToken cancellationToken = default);
}
