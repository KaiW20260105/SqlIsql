using SqlIsql.Connections;

namespace SqlIsql.Transactions;

public enum TransactionStatus
{
    None,
    OpenReadOnly,
    OpenWithChanges,
    OpenUnknown,
    RollbackRequired,
    Lost,
    Unknown
}

public enum ChangeEvidence
{
    Unknown,
    NoChanges,
    HasChanges
}

/// <summary>Server-truth snapshot read by the state probe after every batch.</summary>
public sealed record SessionTransactionState(
    TransactionStatus Status,
    int TranCount,
    int XactState,
    bool ImplicitTransactionsOn,
    ChangeEvidence Evidence,
    DateTimeOffset ObservedAt)
{
    public bool IsPending => Status is TransactionStatus.OpenWithChanges
        or TransactionStatus.OpenUnknown
        or TransactionStatus.RollbackRequired
        or TransactionStatus.Lost;
}

public sealed class TransactionStateChangedEventArgs(SessionId sessionId, SessionTransactionState previous, SessionTransactionState current) : EventArgs
{
    public SessionId SessionId { get; } = sessionId;
    public SessionTransactionState Previous { get; } = previous;
    public SessionTransactionState Current { get; } = current;
}

public enum CloseDecision
{
    Cancel,
    Commit,
    Rollback,
    DiscardGridEdits,
    ApplyGridEdits,
    Proceed
}

/// <summary>Kinds of transaction-control statements detected in user SQL.</summary>
public enum TransactionStatementKind
{
    None,
    Commit,
    Rollback,
    BeginTransaction,
    SaveTransaction,
    SetImplicitTransactionsOff
}

public sealed record TransactionStatementInfo(TransactionStatementKind Kind, string? Name, bool IsRollbackToSavepoint);
