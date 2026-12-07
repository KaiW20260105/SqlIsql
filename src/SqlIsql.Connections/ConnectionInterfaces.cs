using Microsoft.Data.SqlClient;

namespace SqlIsql.Connections;

/// <summary>
/// One user session = one dedicated physical connection (one per tab; Pooling=false, ConnectRetryCount=0, MARS off).
/// </summary>
public interface ISqlSession : IAsyncDisposable
{
    SessionId Id { get; }
    ConnectionProfile Profile { get; }
    SessionHealth Health { get; }
    string? CurrentDatabase { get; }

    /// <summary>
    /// Underlying driver connection. Intended for use only by the Execution and Transactions components
    /// (all commands for a tab, including grid edits, must run on this one connection).
    /// </summary>
    SqlConnection UnderlyingConnection { get; }

    event EventHandler<SessionHealthChangedEventArgs>? HealthChanged;

    Task OpenAsync(CancellationToken cancellationToken = default);
    Task CloseAsync(CancellationToken cancellationToken = default);

    /// <summary>Liveness check; updates <see cref="Health"/> to Lost if the connection is no longer usable.</summary>
    Task CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>Creates and tracks user sessions (strictly one session per tab).</summary>
public interface ISessionManager
{
    IReadOnlyCollection<ISqlSession> Sessions { get; }
    Task<ISqlSession> CreateSessionAsync(ConnectionProfile profile, CancellationToken cancellationToken = default);
    Task CloseSessionAsync(SessionId sessionId, CancellationToken cancellationToken = default);
}

/// <summary>Separate connections for metadata, autocomplete, and editability probes; never the user session.</summary>
public interface IAuxiliaryConnectionProvider
{
    Task<SqlConnection> OpenAsync(ConnectionProfile profile, CancellationToken cancellationToken = default);
}

public interface IConnectionProfileStore
{
    Task<IReadOnlyList<ConnectionProfile>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<ConnectionProfile?> GetAsync(ProfileId id, CancellationToken cancellationToken = default);
    Task SaveAsync(ConnectionProfile profile, CancellationToken cancellationToken = default);
    Task DeleteAsync(ProfileId id, CancellationToken cancellationToken = default);
}

/// <summary>OS-protected secret storage (Windows Credential Manager, DPAPI fallback). Never plaintext on disk.</summary>
public interface ICredentialStore
{
    Task SaveAsync(ProfileId id, ConnectionCredentials credentials, CancellationToken cancellationToken = default);
    Task<ConnectionCredentials?> GetAsync(ProfileId id, CancellationToken cancellationToken = default);
    Task DeleteAsync(ProfileId id, CancellationToken cancellationToken = default);
}

public interface IAuthenticationProvider
{
    AuthenticationMode Mode { get; }
    Task<ConnectionCredentials?> ResolveCredentialsAsync(ConnectionProfile profile, CancellationToken cancellationToken = default);
}

public interface IConnectionStringFactory
{
    /// <summary>Builds the connection string at connect time; the result must never be logged.</summary>
    string Create(ConnectionProfile profile, ConnectionCredentials? credentials);
}

public interface IConnectionStatusMonitor
{
    void Attach(ISqlSession session);
    void Detach(SessionId sessionId);
    SessionHealth GetHealth(SessionId sessionId);
    event EventHandler<SessionHealthChangedEventArgs>? HealthChanged;
}

public interface IAutoReconnector
{
    /// <param name="hadPendingTransaction">True when the lost session had an open transaction; reconnect-and-continue is then forbidden.</param>
    Task<ReconnectDecision> EvaluateAsync(ISqlSession session, bool hadPendingTransaction, CancellationToken cancellationToken = default);
    Task<ISqlSession> ReconnectAsync(ISqlSession lostSession, CancellationToken cancellationToken = default);
}
