using NSubstitute;
using Shouldly;
using SqlIsql.Connections;

namespace SqlIsql.Connections.Tests;

public class AuthenticationProviderTests
{
    private static ConnectionProfile P(AuthenticationMode m, string? user) => new()
    {
        Id = ProfileId.New(), Name = "p", Server = "s", Authentication = m, UserName = user
    };

    [Fact]
    public async Task Windows_provider_needs_no_credentials()
    {
        (await new WindowsAuthenticationProvider().ResolveCredentialsAsync(P(AuthenticationMode.WindowsIntegrated, null))).ShouldBeNull();
    }

    [Fact]
    public async Task Sql_provider_returns_password_from_credential_store()
    {
        var store = Substitute.For<ICredentialStore>();
        var profile = P(AuthenticationMode.SqlServer, "bob");
        store.GetAsync(profile.Id, Arg.Any<CancellationToken>()).Returns(new ConnectionCredentials("bob", "secret"));
        var c = await new SqlServerAuthenticationProvider(store).ResolveCredentialsAsync(profile);
        c.ShouldBe(new ConnectionCredentials("bob", "secret"));
    }

    [Fact]
    public async Task Sql_provider_returns_null_when_nothing_stored()
    {
        var store = Substitute.For<ICredentialStore>();
        var profile = P(AuthenticationMode.SqlServer, "bob");
        store.GetAsync(profile.Id, Arg.Any<CancellationToken>()).Returns((ConnectionCredentials?)null);
        (await new SqlServerAuthenticationProvider(store).ResolveCredentialsAsync(profile)).ShouldBeNull();
    }
}
