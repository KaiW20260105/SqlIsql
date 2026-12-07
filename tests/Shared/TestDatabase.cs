using Microsoft.Data.SqlClient;

namespace SqlIsql.Testing;

/// <summary>
/// Safe integration-test environment: a private LocalDB instance created only for this project.
/// Integration tests are skipped (never silently passed) if it is unavailable. Nothing else is ever targeted.
/// </summary>
public static class TestDatabase
{
    public const string Server = @"(localdb)\SqlIsqlTest";
    public const string Database = "SqlIsqlTestDb";
    public const string SqlLogin = "sqlisql_test_login";

    // Generated per run; exists only in memory and in the throw-away test instance.
    public static string SqlLoginPassword { get; } = "Aa1!" + Guid.NewGuid().ToString("N");

    private static readonly Lazy<string?> Init = new(Initialize);

    /// <summary>Null when available; otherwise the reason it is not.</summary>
    public static string? UnavailableReason => Init.Value;

    public static string AdminConnectionString(string database = Database) =>
        new SqlConnectionStringBuilder
        {
            DataSource = Server,
            InitialCatalog = database,
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            Encrypt = SqlConnectionEncryptOption.Optional,
            Pooling = false
        }.ConnectionString;

    public static void RequireAvailable() => Xunit.Assert.SkipUnless(UnavailableReason is null, UnavailableReason ?? "");

    public static SqlConnection OpenAdmin()
    {
        var c = new SqlConnection(AdminConnectionString());
        c.Open();
        return c;
    }

    public static void Exec(string sql)
    {
        using var c = OpenAdmin();
        using var cmd = new SqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }

    public static T? Scalar<T>(string sql)
    {
        using var c = OpenAdmin();
        using var cmd = new SqlCommand(sql, c);
        var v = cmd.ExecuteScalar();
        return v is null or DBNull ? default : (T)Convert.ChangeType(v, typeof(T));
    }

    private static string? Initialize()
    {
        try
        {
            using (var master = new SqlConnection(AdminConnectionString("master")))
            {
                master.Open();
                Run(master, $"IF DB_ID('{Database}') IS NULL CREATE DATABASE [{Database}]");
                Run(master, $"IF SUSER_ID('{SqlLogin}') IS NOT NULL DROP LOGIN [{SqlLogin}]");
                Run(master, $"CREATE LOGIN [{SqlLogin}] WITH PASSWORD = '{SqlLoginPassword}', CHECK_POLICY = OFF");
            }
            using var db = OpenAdmin();
            Run(db, $"IF USER_ID('{SqlLogin}') IS NOT NULL DROP USER [{SqlLogin}]");
            Run(db, $"CREATE USER [{SqlLogin}] FOR LOGIN [{SqlLogin}]; ALTER ROLE db_owner ADD MEMBER [{SqlLogin}]");
            return null;
        }
        catch (Exception ex)
        {
            return "Test SQL Server " + Server + " unavailable: " + ex.Message;
        }
    }

    private static void Run(SqlConnection c, string sql)
    {
        using var cmd = new SqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }
}
