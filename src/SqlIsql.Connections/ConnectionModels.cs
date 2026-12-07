namespace SqlIsql.Connections;

public enum AuthenticationMode
{
    WindowsIntegrated,
    SqlServer
}

public enum EnvironmentTag
{
    None,
    Development,
    Test,
    Staging,
    Production
}

/// <summary>Saved connection profile. Never contains a password (see <see cref="ICredentialStore"/>).</summary>
public sealed record ConnectionProfile
{
    public required ProfileId Id { get; init; }
    public required string Name { get; init; }
    public required string Server { get; init; }
    public string? Database { get; init; }
    public AuthenticationMode Authentication { get; init; } = AuthenticationMode.WindowsIntegrated;
    public string? UserName { get; init; }
    public bool Encrypt { get; init; } = true;
    public bool TrustServerCertificate { get; init; }
    public int ConnectTimeoutSeconds { get; init; } = 15;
    public string ApplicationName { get; init; } = "SqlIsql";
    public EnvironmentTag Environment { get; init; } = EnvironmentTag.None;
    public bool SavePassword { get; init; }
    public bool AutoReconnect { get; init; }
}

/// <summary>Credentials resolved at connect time only; never logged, never persisted in history.</summary>
public sealed record ConnectionCredentials(string UserName, string Password);

public enum SessionHealth
{
    Disconnected,
    Connecting,
    Connected,
    Busy,
    Lost,
    Reconnecting
}

public sealed class SessionHealthChangedEventArgs(SessionId sessionId, SessionHealth previous, SessionHealth current) : EventArgs
{
    public SessionId SessionId { get; } = sessionId;
    public SessionHealth Previous { get; } = previous;
    public SessionHealth Current { get; } = current;
}

public enum ReconnectAction
{
    DoNotReconnect,
    ReconnectAutomatically,
    PromptUser
}

/// <summary>Result of evaluating whether a lost session may be reconnected (never when work was pending, see FR-TX-13).</summary>
public sealed record ReconnectDecision(ReconnectAction Action, string Reason);

/// <summary>Connection failure with a message that never contains secrets.</summary>
public sealed class ConnectionFailedException(string message, int? sqlErrorNumber = null, Exception? inner = null) : Exception(message, inner)
{
    public int? SqlErrorNumber { get; } = sqlErrorNumber;
}
