using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SqlIsql.Connections;
using SqlIsql.Execution;
using SqlIsql.SqlAnywhere;

namespace SqlIsql.Desktop;

public sealed record DataPullCredentials(bool SqlServerWindowsAuth, string SqlUser, string SqlPassword, string AsaUser, string AsaPassword, bool Encrypt = false);

public enum DataPullOutcome { Done, Failed, Skipped }

public sealed record DataPullStoreResult(string Pid, DataPullOutcome Outcome, string Message, IReadOnlyList<string> Files);

/// <summary>
/// Runs one script against a list of stores, one store at a time: connect, execute, write every result set to a
/// header-first comma-delimited CSV, disconnect. Nothing is ever committed (closing the connection rolls back).
/// </summary>
public sealed class DataPullRunner
{
    private readonly InMemoryCredentialStore _credentials = new();
    private readonly SqlServerSessionManager _sessions;
    private readonly SqlExecutor _executor;

    public DataPullRunner()
    {
        var factory = new SqlServerConnectionStringFactory();
        _sessions = new SqlServerSessionManager(factory, [new WindowsAuthenticationProvider(), new SqlServerAuthenticationProvider(_credentials)]);
        _executor = new SqlExecutor(new ScriptSplitter(), new RowLimitPolicy(), new TruncationPlanner(), new SqlErrorTranslator(),
            new ExecutionStatisticsCollector(), new QueryCancellationService());
    }

    /// <summary>
    /// Splits a pasted PID list on whitespace, commas and semicolons (so surrounding spaces vanish) and left-pads
    /// every PID to 4 characters with zeros. Duplicates are dropped, order is kept.
    /// </summary>
    public static List<string> ParsePids(string text) =>
        text.Split([' ', '\t', '\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.PadLeft(4, '0'))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>"PID" + store PID + "_" + description; further result sets of the same script get _2, _3 ...</summary>
    public static string FileName(string pid, string description, int resultSetNumber)
    {
        var clean = Regex.Replace(description.Trim(), "[" + Regex.Escape(new string(Path.GetInvalidFileNameChars())) + "]", "_");
        if (clean.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) clean = clean[..^4];
        var name = $"PID{pid}" + (clean.Length > 0 ? "_" + clean : "") + (resultSetNumber > 1 ? $"_{resultSetNumber}" : "");
        return name + ".csv";
    }

    public async Task<DataPullStoreResult> RunStoreAsync(StoreServer? store, string pid, string sql, string folder, string description,
        DataPullCredentials credentials, CancellationToken cancellationToken)
    {
        if (store is null) return new(pid, DataPullOutcome.Skipped, "Not found among the active database servers in the store export.", []);
        if (store.IpAddress.Length == 0) return new(pid, DataPullOutcome.Skipped, "The export has no IP address for this PID.", []);

        try
        {
            var request = new ExecutionRequest(sql, ExecutionScope.AllText, RowLimit.Unlimited);
            ExecutionResult result;
            if (store.DbType == StoreDbType.Sybase)
            {
                var driver = AsaDsnCatalog.FindDriver() ?? throw new InvalidOperationException("No 64-bit SQL Anywhere ODBC driver is installed on this PC.");
                var info = new AsaConnectionInfo(null, null, credentials.AsaUser, credentials.AsaPassword) { Host = store.IpAddress, DriverName = driver };
                await using var asa = new AsaSession(info);
                await asa.OpenAsync(cancellationToken);
                result = await new AsaExecutor().ExecuteAsync(asa, request, cancellationToken);
            }
            else if (store.DbType == StoreDbType.MsSql)
            {
                var profile = new ConnectionProfile
                {
                    Id = ProfileId.New(), Name = store.IpAddress, Server = $"{store.IpAddress},{ConnectDialog.DefaultSqlPort}", Database = null,
                    Authentication = credentials.SqlServerWindowsAuth ? AuthenticationMode.WindowsIntegrated : AuthenticationMode.SqlServer,
                    UserName = credentials.SqlServerWindowsAuth ? null : credentials.SqlUser, TrustServerCertificate = true, Encrypt = credentials.Encrypt
                };
                if (!credentials.SqlServerWindowsAuth)
                    await _credentials.SaveAsync(profile.Id, new ConnectionCredentials(credentials.SqlUser, credentials.SqlPassword), cancellationToken);
                var session = await _sessions.CreateSessionAsync(profile, cancellationToken);
                try
                {
                    try { await DatabaseChooser.UseDefaultAsync(session.UnderlyingConnection); }
                    catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException) { }
                    result = await _executor.ExecuteAsync(session, request, null, cancellationToken);
                }
                finally
                {
                    await _sessions.CloseSessionAsync(session.Id);
                    await _credentials.DeleteAsync(profile.Id);
                }
            }
            else
            {
                return new(pid, DataPullOutcome.Skipped, "The export does not say whether this store uses Sybase or MSSQL.", []);
            }

            if (result.WasCancelled) return new(pid, DataPullOutcome.Failed, "Cancelled.", []);
            if (result.Messages.FirstOrDefault(m => m.Severity == MessageSeverity.Error) is { } error)
                return new(pid, DataPullOutcome.Failed, error.Text, []);
            if (result.ResultSets.Count == 0) return new(pid, DataPullOutcome.Failed, "The script returned no result set, so no file was written.", []);

            var files = new List<string>();
            for (var i = 0; i < result.ResultSets.Count; i++)
            {
                var path = Path.Combine(folder, FileName(pid, description, i + 1));
                ResultExporter.WriteCsv(path, result.ResultSets[i]);
                files.Add(path);
            }

            var rows = result.ResultSets.Sum(r => (long)r.Rows.RowCount);
            return new(pid, DataPullOutcome.Done, $"{rows:N0} rows in {files.Count} file(s).", files);
        }
        catch (OperationCanceledException)
        {
            return new(pid, DataPullOutcome.Failed, "Cancelled.", []);
        }
        catch (Exception ex)
        {
            return new(pid, DataPullOutcome.Failed, ex.Message, []);
        }
    }
}
