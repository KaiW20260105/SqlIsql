using Microsoft.Data.SqlClient;

namespace SqlIsql.Connections;

// All classes in this file are Step 4 (STUBS) placeholders: no behaviour is implemented.

public sealed class AuxiliaryConnectionProvider(IConnectionStringFactory connectionStringFactory, IEnumerable<IAuthenticationProvider> authenticationProviders) : IAuxiliaryConnectionProvider
{
    public async Task<SqlConnection> OpenAsync(ConnectionProfile profile, CancellationToken cancellationToken = default)
    {
        var provider = authenticationProviders.FirstOrDefault(p => p.Mode == profile.Authentication)
            ?? throw new InvalidOperationException($"No authentication provider for {profile.Authentication}.");
        var credentials = await provider.ResolveCredentialsAsync(profile, cancellationToken).ConfigureAwait(false);
        var connection = new SqlConnection(connectionStringFactory.Create(profile, credentials));
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

public sealed class JsonConnectionProfileStore : IConnectionProfileStore
{
    public Task<IReadOnlyList<ConnectionProfile>> GetAllAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task<ConnectionProfile?> GetAsync(ProfileId id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task SaveAsync(ConnectionProfile profile, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task DeleteAsync(ProfileId id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
}

public sealed class WindowsCredentialStore : ICredentialStore
{
    public Task SaveAsync(ProfileId id, ConnectionCredentials credentials, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task<ConnectionCredentials?> GetAsync(ProfileId id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task DeleteAsync(ProfileId id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
}

public sealed class ConnectionStatusMonitor : IConnectionStatusMonitor
{
    public event EventHandler<SessionHealthChangedEventArgs>? HealthChanged;

    public void Attach(ISqlSession session) => throw new NotImplementedException();
    public void Detach(SessionId sessionId) => throw new NotImplementedException();
    public SessionHealth GetHealth(SessionId sessionId) => throw new NotImplementedException();
}

public sealed class AutoReconnector : IAutoReconnector
{
    public Task<ReconnectDecision> EvaluateAsync(ISqlSession session, bool hadPendingTransaction, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public Task<ISqlSession> ReconnectAsync(ISqlSession lostSession, CancellationToken cancellationToken = default) => throw new NotImplementedException();
}
