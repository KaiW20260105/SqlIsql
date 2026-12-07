using Microsoft.Data.SqlClient;

namespace SqlIsql.Connections;

public sealed class SqlServerConnectionStringFactory : IConnectionStringFactory
{
    public string Create(ConnectionProfile profile, ConnectionCredentials? credentials)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var b = new SqlConnectionStringBuilder
        {
            DataSource = profile.Server,
            ApplicationName = profile.ApplicationName,
            ConnectTimeout = profile.ConnectTimeoutSeconds,
            Encrypt = profile.Encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            TrustServerCertificate = profile.TrustServerCertificate,
            // One dedicated physical connection per session (approved transaction design).
            Pooling = false,
            MultipleActiveResultSets = false,
            ConnectRetryCount = 0
        };

        if (!string.IsNullOrWhiteSpace(profile.Database))
            b.InitialCatalog = profile.Database;

        if (profile.Authentication == AuthenticationMode.WindowsIntegrated)
        {
            b.IntegratedSecurity = true;
        }
        else
        {
            if (credentials is null || string.IsNullOrEmpty(credentials.UserName))
                throw new ArgumentException("SQL Server authentication requires a user name and password.", nameof(credentials));
            b.IntegratedSecurity = false;
            b.UserID = credentials.UserName;
            b.Password = credentials.Password;
        }

        return b.ConnectionString;
    }
}

public sealed class WindowsAuthenticationProvider : IAuthenticationProvider
{
    public AuthenticationMode Mode => AuthenticationMode.WindowsIntegrated;

    public Task<ConnectionCredentials?> ResolveCredentialsAsync(ConnectionProfile profile, CancellationToken cancellationToken = default)
        => Task.FromResult<ConnectionCredentials?>(null);
}

public sealed class SqlServerAuthenticationProvider(ICredentialStore credentialStore) : IAuthenticationProvider
{
    public AuthenticationMode Mode => AuthenticationMode.SqlServer;

    public Task<ConnectionCredentials?> ResolveCredentialsAsync(ConnectionProfile profile, CancellationToken cancellationToken = default)
        => credentialStore.GetAsync(profile.Id, cancellationToken);
}

public sealed class SqlSession : ISqlSession
{
    private readonly SqlConnection _connection;
    private SessionHealth _health = SessionHealth.Disconnected;

    public SqlSession(ConnectionProfile profile, string connectionString)
    {
        Profile = profile;
        _connection = new SqlConnection(connectionString);
    }

    public SessionId Id { get; } = SessionId.New();
    public ConnectionProfile Profile { get; }
    public SessionHealth Health => _health;
    public string? CurrentDatabase => _health == SessionHealth.Connected || _health == SessionHealth.Busy ? _connection.Database : null;
    public SqlConnection UnderlyingConnection => _connection;

    public event EventHandler<SessionHealthChangedEventArgs>? HealthChanged;

    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        SetHealth(SessionHealth.Connecting);
        try
        {
            await _connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            SetHealth(SessionHealth.Connected);
        }
        catch (SqlException ex)
        {
            SetHealth(SessionHealth.Disconnected);
            throw new ConnectionFailedException(ex.Message, ex.Number, ex);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or TimeoutException)
        {
            SetHealth(SessionHealth.Disconnected);
            throw new ConnectionFailedException(ex.Message, null, ex);
        }
        catch
        {
            SetHealth(SessionHealth.Disconnected);
            throw;
        }
    }

    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (_health == SessionHealth.Disconnected) return;
        try
        {
            await _connection.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            // The connection is being discarded; the server drops any open transaction.
        }
        SetHealth(SessionHealth.Disconnected);
    }

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (_health is SessionHealth.Disconnected or SessionHealth.Lost) return;
        try
        {
            await using var cmd = new SqlCommand("SELECT 1", _connection) { CommandTimeout = 5 };
            await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            SetHealth(SessionHealth.Lost);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);
    }

    private void SetHealth(SessionHealth next)
    {
        var previous = _health;
        if (previous == next) return;
        _health = next;
        HealthChanged?.Invoke(this, new SessionHealthChangedEventArgs(Id, previous, next));
    }
}

public sealed class SqlServerSessionManager(
    IConnectionStringFactory connectionStringFactory,
    IEnumerable<IAuthenticationProvider> authenticationProviders) : ISessionManager
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<SessionId, ISqlSession> _sessions = new();

    public IReadOnlyCollection<ISqlSession> Sessions => _sessions.Values.ToArray();

    public async Task<ISqlSession> CreateSessionAsync(ConnectionProfile profile, CancellationToken cancellationToken = default)
    {
        var provider = authenticationProviders.FirstOrDefault(p => p.Mode == profile.Authentication)
            ?? throw new ConnectionFailedException($"No authentication provider is available for {profile.Authentication}.");

        var credentials = await provider.ResolveCredentialsAsync(profile, cancellationToken).ConfigureAwait(false);
        if (profile.Authentication == AuthenticationMode.SqlServer && (credentials is null || string.IsNullOrEmpty(credentials.Password)))
            throw new ConnectionFailedException("No password is available for this SQL Server login. Enter the password and try again.");

        var session = new SqlSession(profile, connectionStringFactory.Create(profile, credentials));
        try
        {
            await session.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _sessions[session.Id] = session;
        return session;
    }

    public async Task CloseSessionAsync(SessionId sessionId, CancellationToken cancellationToken = default)
    {
        if (_sessions.TryRemove(sessionId, out var session))
            await session.DisposeAsync().ConfigureAwait(false);
    }
}
