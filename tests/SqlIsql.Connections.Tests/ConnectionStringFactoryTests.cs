using Microsoft.Data.SqlClient;
using Shouldly;
using SqlIsql.Connections;

namespace SqlIsql.Connections.Tests;

public class ConnectionStringFactoryTests
{
    private static ConnectionProfile Profile(AuthenticationMode mode = AuthenticationMode.WindowsIntegrated, string? user = null) => new()
    {
        Id = ProfileId.New(),
        Name = "p",
        Server = "srv",
        Database = "db1",
        Authentication = mode,
        UserName = user
    };

    private static SqlConnectionStringBuilder Parse(string cs) => new(cs);

    [Fact]
    public void Windows_auth_uses_integrated_security_and_no_password()
    {
        var b = Parse(new SqlServerConnectionStringFactory().Create(Profile(), null));
        b.IntegratedSecurity.ShouldBeTrue();
        b.Password.ShouldBeEmpty();
        b.UserID.ShouldBeEmpty();
        b.DataSource.ShouldBe("srv");
        b.InitialCatalog.ShouldBe("db1");
    }

    [Fact]
    public void Sql_auth_uses_supplied_credentials()
    {
        var b = Parse(new SqlServerConnectionStringFactory().Create(Profile(AuthenticationMode.SqlServer), new ConnectionCredentials("bob", "pw!")));
        b.IntegratedSecurity.ShouldBeFalse();
        b.UserID.ShouldBe("bob");
        b.Password.ShouldBe("pw!");
    }

    [Fact]
    public void Session_connection_is_dedicated_unpooled_without_mars_or_retry()
    {
        var b = Parse(new SqlServerConnectionStringFactory().Create(Profile(), null));
        b.Pooling.ShouldBeFalse();
        b.MultipleActiveResultSets.ShouldBeFalse();
        b.ConnectRetryCount.ShouldBe(0);
    }

    [Fact]
    public void Application_name_and_timeout_come_from_profile()
    {
        var p = Profile() with { ApplicationName = "SqlIsql-x", ConnectTimeoutSeconds = 7, TrustServerCertificate = true, Encrypt = false };
        var b = Parse(new SqlServerConnectionStringFactory().Create(p, null));
        b.ApplicationName.ShouldBe("SqlIsql-x");
        b.ConnectTimeout.ShouldBe(7);
        b.TrustServerCertificate.ShouldBeTrue();
    }

    [Fact]
    public void Windows_auth_ignores_any_supplied_credentials()
    {
        var b = Parse(new SqlServerConnectionStringFactory().Create(Profile(), new ConnectionCredentials("bob", "pw")));
        b.IntegratedSecurity.ShouldBeTrue();
        b.Password.ShouldBeEmpty();
    }

    [Fact]
    public void Sql_auth_without_credentials_is_rejected()
    {
        Should.Throw<ArgumentException>(() => new SqlServerConnectionStringFactory().Create(Profile(AuthenticationMode.SqlServer), null));
    }
}
