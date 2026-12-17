using System.Data.Odbc;

namespace SqlIsql.SqlAnywhere;

/// <summary>How to reach a SQL Anywhere / Sybase ASA database through an ODBC data source.</summary>
public sealed record AsaConnectionInfo(string? DsnName, string? DsnFile, string UserId, string Password)
{
    /// <summary>Direct connection without a DSN: the host (and optionally engine / database name) is used with <see cref="DriverName"/>.</summary>
    public string? Host { get; init; }
    public string? ServerName { get; init; }
    public string? DatabaseName { get; init; }
    public string? DriverName { get; init; }

    /// <summary>Extra ODBC connection parameters (e.g. AUTH=..., APP=...), appended as typed. May contain secrets.</summary>
    public string? ExtraParams { get; init; }

    /// <summary>SQL run right after connecting (e.g. SET TEMPORARY OPTION CONNECTION_AUTHENTICATION=...). May contain secrets.</summary>
    public string? InitSql { get; init; }

    public string DisplayName => !string.IsNullOrWhiteSpace(Host) ? Host! : !string.IsNullOrWhiteSpace(DsnName) ? DsnName! : System.IO.Path.GetFileNameWithoutExtension(DsnFile ?? "") is { Length: > 0 } f ? f : "ASA";

    /// <summary>Built at connect time only; contains the password and must never be logged or shown.</summary>
    public string BuildConnectionString(bool prefetch = false)
    {
        var direct = !string.IsNullOrWhiteSpace(Host);
        if (!direct && string.IsNullOrWhiteSpace(DsnName) && string.IsNullOrWhiteSpace(DsnFile))
            throw new ArgumentException("An ODBC data source name, data source file or host is required.");
        if (direct && string.IsNullOrWhiteSpace(DriverName))
            throw new ArgumentException("No SQL Anywhere ODBC driver was found for a direct host connection.");

        var parts = new List<string>();
        if (direct)
        {
            parts.Add($"DRIVER={{{DriverName!.Trim()}}}");
            parts.Add($"HOST={Escape(Host!.Trim())}");
            if (!string.IsNullOrWhiteSpace(ServerName)) parts.Add($"ServerName={Escape(ServerName.Trim())}");
            if (!string.IsNullOrWhiteSpace(DatabaseName)) parts.Add($"DatabaseName={Escape(DatabaseName.Trim())}");
        }
        else
            parts.Add(!string.IsNullOrWhiteSpace(DsnName) ? $"DSN={Escape(DsnName!.Trim())}" : $"FILEDSN={Escape(DsnFile!.Trim())}");
        if (!string.IsNullOrWhiteSpace(UserId)) parts.Add($"UID={Escape(UserId.Trim())}");
        if (!string.IsNullOrEmpty(Password)) parts.Add($"PWD={Escape(Password)}");
        if (!string.IsNullOrWhiteSpace(ExtraParams)) parts.Add(ExtraParams.Trim().Trim(';'));
        // Block fetching, like dbisql/JDBC: the driver pulls many rows per round trip instead of ~10.
        if (prefetch) parts.Add("Prefetch=Always;PrefetchRows=1000;PrefetchBuffer=4M");
        return string.Join(';', parts);
    }

    private static string Escape(string value) =>
        value.IndexOfAny([';', '{', '}', '=']) >= 0 ? "{" + value.Replace("}", "}}") + "}" : value;
}

public sealed class AsaConnectionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// One dedicated ODBC connection per tab, always inside a manual-commit transaction: nothing is committed
/// until the user commits. Pending-change tracking is inferred client-side from the statements that ran.
/// </summary>
public sealed class AsaSession : IAsyncDisposable
{
    private OdbcConnection _connection;
    private OdbcTransaction? _transaction;
    private volatile OdbcCommand? _running;

    public AsaSession(AsaConnectionInfo info)
    {
        Info = info;
        _connection = new OdbcConnection(info.BuildConnectionString());
    }

    public Guid Id { get; } = Guid.NewGuid();
    public AsaConnectionInfo Info { get; }
    public string DisplayName => Info.DisplayName;
    public bool IsOpen => _connection.State == System.Data.ConnectionState.Open;

    /// <summary>True after a statement that may have changed data ran and no COMMIT/ROLLBACK/DDL has followed.</summary>
    public bool HasPendingChanges { get; private set; }

    public OdbcConnection Connection => _connection;

    /// <summary>The server's Authenticated property right after the init SQL ran (null when no init SQL).</summary>
    public string? InitAuthenticated { get; private set; }

    /// <summary>Error from the init SQL, if it failed (the connection itself stays open).</summary>
    public string? InitError { get; private set; }

    /// <summary>Creates a command on this session's connection and open transaction (for catalog lookups).</summary>
    public System.Data.Common.DbCommand CreateLookupCommand(string sql) => CreateCommand(sql);

    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await Task.Run(() =>
            {
                try { _connection.Open(); }
                catch (Exception ex) when (ex is OdbcException or InvalidOperationException)
                {
                    // Driver rejected the prefetch settings: retry with the plain connection string.
                    _connection.Dispose();
                    _connection = new OdbcConnection(Info.BuildConnectionString());
                    _connection.Open();
                }

                _transaction = _connection.BeginTransaction();

                if (!string.IsNullOrWhiteSpace(Info.InitSql))
                {
                    try
                    {
                        using (var init = CreateCommand(Info.InitSql)) init.ExecuteNonQuery();
                        using var chk = CreateCommand("SELECT connection_property('Authenticated')");
                        InitAuthenticated = chk.ExecuteScalar()?.ToString();
                    }
                    catch (Exception ex) when (ex is OdbcException or InvalidOperationException)
                    {
                        InitError = ex.Message;
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OdbcException or InvalidOperationException or ArgumentException)
        {
            // Never echo the connection string: it contains the password.
            throw new AsaConnectionException(ex.Message, ex);
        }
    }

    internal OdbcCommand CreateCommand(string sql) =>
        new(sql, _connection, _transaction) { CommandTimeout = 0 };

    internal void SetRunning(OdbcCommand? command) => _running = command;

    private IntPtr _nativeStmt;
    internal void SetNativeStatement(IntPtr stmt) => _nativeStmt = stmt;

    public bool Cancel()
    {
        var native = _nativeStmt;
        if (native != IntPtr.Zero) { try { NativeOdbcStatement.Cancel(native); return true; } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { } }
        var cmd = _running;
        if (cmd is null) return false;
        try { cmd.Cancel(); return true; }
        catch (Exception ex) when (ex is OdbcException or InvalidOperationException) { return false; }
    }

    public Task<AsaTableInfo> GetTableInfoAsync(AsaTableRef table) =>
        Task.Run(() =>
        {
            try { return AsaGridSql.ReadTableInfo(_connection, _transaction, table); }
            catch (Exception ex) when (ex is OdbcException or InvalidOperationException) { throw new AsaConnectionException(ex.Message, ex); }
        });

    /// <summary>
    /// Runs grid statements on this connection inside the open transaction, all-or-nothing via a savepoint. Never commits.
    /// Each statement must affect exactly one row.
    /// </summary>
    public Task<AsaApplyReport> ApplyGridAsync(IReadOnlyList<AsaGridStatement> statements) =>
        Task.Run(() =>
        {
            var savepoint = false;
            string? auth = null;
            if (!string.IsNullOrWhiteSpace(Info.InitSql))
            {
                try
                {
                    using (var init = CreateCommand(Info.InitSql)) init.ExecuteNonQuery();
                    using var chk = CreateCommand("SELECT connection_property('Authenticated')");
                    auth = chk.ExecuteScalar()?.ToString();
                }
                catch (Exception ex) when (ex is OdbcException or InvalidOperationException) { auth = "init failed: " + ex.Message; }
            }

            try
            {
                using var sp = CreateCommand("SAVEPOINT sqlisql_grid");
                sp.ExecuteNonQuery();
                savepoint = true;
            }
            catch (Exception ex) when (ex is OdbcException or InvalidOperationException) { }

            var applied = 0;
            foreach (var st in statements)
            {
                try
                {
                    using var cmd = CreateCommand(st.Sql);
                    foreach (var p in st.Parameters) cmd.Parameters.Add(new OdbcParameter { Value = p ?? DBNull.Value });
                    var n = cmd.ExecuteNonQuery();
                    if (n != 1) throw new InvalidOperationException($"{n} rows were affected instead of 1; the row was probably changed or deleted by someone else.");
                    applied++;
                    HasPendingChanges = true;
                }
                catch (Exception ex) when (ex is OdbcException or InvalidOperationException)
                {
                    var rolledBack = false;
                    if (savepoint)
                    {
                        try { using var rb = CreateCommand("ROLLBACK TO SAVEPOINT sqlisql_grid"); rb.ExecuteNonQuery(); rolledBack = true; }
                        catch (Exception ex2) when (ex2 is OdbcException or InvalidOperationException) { }
                    }

                    var msg = ex is OdbcException oe && oe.Errors.Count > 0 ? oe.Errors[0].Message : ex.Message;
                    if (auth is not null) msg += $" (Authenticated = {auth})";
                    return new AsaApplyReport(false, rolledBack ? 0 : applied, st.Tag, msg, rolledBack);
                }
            }

            if (savepoint)
            {
                try { using var rel = CreateCommand("RELEASE SAVEPOINT sqlisql_grid"); rel.ExecuteNonQuery(); }
                catch (Exception ex) when (ex is OdbcException or InvalidOperationException) { }
            }

            return new AsaApplyReport(true, applied, null, null, false);
        });

    internal void SetPending(bool pending) => HasPendingChanges = pending;

    public Task CommitAsync() => EndAsync(commit: true);
    public Task RollbackAsync() => EndAsync(commit: false);

    private Task EndAsync(bool commit) => Task.Run(() =>
    {
        try
        {
            if (commit) _transaction?.Commit(); else _transaction?.Rollback();
            _transaction = _connection.BeginTransaction();
            HasPendingChanges = false;
        }
        catch (Exception ex) when (ex is OdbcException or InvalidOperationException)
        {
            throw new AsaConnectionException(ex.Message, ex);
        }
    });

    /// <summary>Liveness probe; returns false if the connection can no longer be used.</summary>
    public async Task<bool> IsAliveAsync() => await Task.Run(() =>
    {
        try
        {
            using var cmd = CreateCommand("SELECT 1");
            cmd.CommandTimeout = 5;
            cmd.ExecuteScalar();
            return true;
        }
        catch (Exception ex) when (ex is OdbcException or InvalidOperationException)
        {
            return false;
        }
    }).ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        await Task.Run(() =>
        {
            try { _transaction?.Dispose(); } catch (Exception ex) when (ex is OdbcException or InvalidOperationException) { }
            try { _connection.Close(); } catch (Exception ex) when (ex is OdbcException or InvalidOperationException) { }
            _connection.Dispose();
        }).ConfigureAwait(false);
    }
}
