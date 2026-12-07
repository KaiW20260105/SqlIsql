using Microsoft.Data.SqlClient;
using Shouldly;
using SqlIsql.Connections;
using SqlIsql.Testing;

namespace SqlIsql.Connections.Tests;

/// <summary>Integration tests against the private LocalDB test instance only.</summary>
public class SessionManagerIntegrationTests
{
    private static ConnectionProfile Windows(string? db = TestDatabase.Database, string server = TestDatabase.Server) => new()
    {
        Id = ProfileId.New(), Name = "win", Server = server, Database = db,
        Authentication = AuthenticationMode.WindowsIntegrated, TrustServerCertificate = true, Encrypt = false,
        ConnectTimeoutSeconds = 5
    };

    private static ConnectionProfile SqlAuth(string user) => Windows() with { Authentication = AuthenticationMode.SqlServer, UserName = user };

    private static SqlServerSessionManager Manager(ICredentialStore? store = null)
    {
        store ??= new InMemoryCredentialStore();
        return new SqlServerSessionManager(new SqlServerConnectionStringFactory(),
            [new WindowsAuthenticationProvider(), new SqlServerAuthenticationProvider(store)]);
    }

    private sealed class InMemoryCredentialStore : ICredentialStore
    {
        public Dictionary<ProfileId, ConnectionCredentials> Items { get; } = new();
        public Task SaveAsync(ProfileId id, ConnectionCredentials c, CancellationToken ct = default) { Items[id] = c; return Task.CompletedTask; }
        public Task<ConnectionCredentials?> GetAsync(ProfileId id, CancellationToken ct = default) => Task.FromResult(Items.GetValueOrDefault(id));
        public Task DeleteAsync(ProfileId id, CancellationToken ct = default) { Items.Remove(id); return Task.CompletedTask; }
    }

    [Fact]
    public async Task Windows_auth_connects_and_reports_connected()
    {
        TestDatabase.RequireAvailable();
        var mgr = Manager();
        await using var s = await mgr.CreateSessionAsync(Windows());
        s.Health.ShouldBe(SessionHealth.Connected);
        s.CurrentDatabase.ShouldBe(TestDatabase.Database);
        mgr.Sessions.ShouldContain(s);
    }

    [Fact]
    public async Task Sql_auth_connects_with_stored_credentials()
    {
        TestDatabase.RequireAvailable();
        var store = new InMemoryCredentialStore();
        var profile = SqlAuth(TestDatabase.SqlLogin);
        await store.SaveAsync(profile.Id, new ConnectionCredentials(TestDatabase.SqlLogin, TestDatabase.SqlLoginPassword));
        await using var s = await Manager(store).CreateSessionAsync(profile);
        s.Health.ShouldBe(SessionHealth.Connected);
    }

    [Fact]
    public async Task Bad_password_fails_with_safe_message_and_no_session_left_behind()
    {
        TestDatabase.RequireAvailable();
        const string wrong = "definitely-wrong-pw-123";
        var store = new InMemoryCredentialStore();
        var profile = SqlAuth(TestDatabase.SqlLogin);
        await store.SaveAsync(profile.Id, new ConnectionCredentials(TestDatabase.SqlLogin, wrong));
        var mgr = Manager(store);
        var ex = await Should.ThrowAsync<ConnectionFailedException>(() => mgr.CreateSessionAsync(profile));
        ex.Message.ShouldNotContain(wrong);
        ex.SqlErrorNumber.ShouldBe(18456);
        mgr.Sessions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Sql_auth_without_stored_password_fails_clearly()
    {
        TestDatabase.RequireAvailable();
        var ex = await Should.ThrowAsync<ConnectionFailedException>(() => Manager().CreateSessionAsync(SqlAuth("someone")));
        ex.Message.ShouldContain("password", Case.Insensitive);
    }

    [Fact]
    public async Task Missing_database_fails_with_connection_error()
    {
        TestDatabase.RequireAvailable();
        var ex = await Should.ThrowAsync<ConnectionFailedException>(() => Manager().CreateSessionAsync(Windows("NoSuchDb_" + Guid.NewGuid().ToString("N"))));
        ex.SqlErrorNumber.ShouldBe(4060);
    }

    [Fact]
    public async Task Unreachable_server_fails_with_connection_error()
    {
        await Should.ThrowAsync<ConnectionFailedException>(() => Manager().CreateSessionAsync(Windows(server: @"(localdb)\NoSuchInstance_" + Guid.NewGuid().ToString("N")[..8])));
    }

    [Fact]
    public async Task Disconnect_closes_removes_and_is_idempotent()
    {
        TestDatabase.RequireAvailable();
        var mgr = Manager();
        var s = await mgr.CreateSessionAsync(Windows());
        var states = new List<SessionHealth>();
        s.HealthChanged += (_, e) => states.Add(e.Current);

        await mgr.CloseSessionAsync(s.Id);
        await mgr.CloseSessionAsync(s.Id);

        s.Health.ShouldBe(SessionHealth.Disconnected);
        states.ShouldContain(SessionHealth.Disconnected);
        mgr.Sessions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Reconnect_after_disconnect_gives_a_new_working_session()
    {
        TestDatabase.RequireAvailable();
        var mgr = Manager();
        var first = await mgr.CreateSessionAsync(Windows());
        await mgr.CloseSessionAsync(first.Id);

        await using var second = await mgr.CreateSessionAsync(Windows());
        second.Health.ShouldBe(SessionHealth.Connected);
        second.Id.ShouldNotBe(first.Id);
        Spid(second).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Sessions_to_different_databases_are_independent_and_report_their_own_database()
    {
        TestDatabase.RequireAvailable();
        var mgr = Manager();
        await using var a = await mgr.CreateSessionAsync(Windows());
        await using var b = await mgr.CreateSessionAsync(Windows("master"));
        a.CurrentDatabase.ShouldBe(TestDatabase.Database);
        b.CurrentDatabase.ShouldBe("master");

        await mgr.CloseSessionAsync(b.Id);
        b.Health.ShouldBe(SessionHealth.Disconnected);
        a.Health.ShouldBe(SessionHealth.Connected); // closing one does not affect the other
        mgr.Sessions.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Each_session_has_its_own_physical_connection()
    {
        TestDatabase.RequireAvailable();
        var mgr = Manager();
        await using var a = await mgr.CreateSessionAsync(Windows());
        await using var b = await mgr.CreateSessionAsync(Windows());
        a.Id.ShouldNotBe(b.Id);
        Spid(a).ShouldNotBe(Spid(b));
    }

    [Fact]
    public async Task Killed_connection_is_detected_as_lost()
    {
        TestDatabase.RequireAvailable();
        var mgr = Manager();
        await using var s = await mgr.CreateSessionAsync(Windows());
        var spid = Spid(s);
        TestDatabase.Exec($"KILL {spid}");
        await Task.Delay(500);
        await s.CheckAsync();
        s.Health.ShouldBe(SessionHealth.Lost);
    }

    private static int Spid(ISqlSession s)
    {
        using var cmd = new SqlCommand("SELECT @@SPID", s.UnderlyingConnection);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
