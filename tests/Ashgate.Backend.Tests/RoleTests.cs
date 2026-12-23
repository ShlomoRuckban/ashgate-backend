using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ashgate.Backend.Accounts;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ashgate.Backend.Tests;

public sealed class RoleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Dictionary<string, string?> DevLoginOn = new() { ["Auth:DevLogin:Enabled"] = "true" };

    [Fact]
    public async Task New_accounts_are_Players()
    {
        await using var factory = await StartAsync(DevLoginOn);
        var client = factory.CreateClient();
        var login = await LoginAsync(client, "NewPlayer");

        Assert.Equal(AccountRole.Player, login.Account.Role);
        var me = await (await SendAsync(client, HttpMethod.Get, "/accounts/me", login.Token)).Content.ReadFromJsonAsync<AccountResponse>();
        Assert.Equal(AccountRole.Player, me!.Role);
    }

    [Fact]
    public async Task Roles_are_sent_and_stored_as_names()
    {
        await using var factory = await StartAsync(DevLoginOn);
        var client = factory.CreateClient();
        var login = await LoginAsync(client, "NamedRole");

        var body = await (await SendAsync(client, HttpMethod.Get, "/accounts/me", login.Token)).Content.ReadAsStringAsync();
        Assert.Contains("\"role\":\"Player\"", body);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        var stored = await db.Database
            .SqlQuery<string>($"SELECT \"Role\" AS \"Value\" FROM \"Accounts\" WHERE \"Id\" = {login.Account.Id}")
            .SingleAsync();
        Assert.Equal("Player", stored);
    }

    [Fact]
    public void Role_json_refuses_numbers()
    {
        Assert.Equal("\"Admin\"", JsonSerializer.Serialize(AccountRole.Admin));
        Assert.Equal(AccountRole.Dev, JsonSerializer.Deserialize<AccountRole>("\"Dev\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AccountRole>("3"));
    }

    [Fact]
    public async Task Bootstrap_admins_become_Admin_when_they_log_in_ignoring_case()
    {
        var settings = new Dictionary<string, string?>(DevLoginOn)
        {
            ["Auth:BootstrapAdmins:0"] = "FirstAdmin",
            ["Auth:BootstrapAdmins:1"] = "secondadmin",
        };
        await using var factory = await StartAsync(settings);
        var client = factory.CreateClient();

        Assert.Equal(AccountRole.Admin, (await LoginAsync(client, "FirstAdmin")).Account.Role);
        Assert.Equal(AccountRole.Admin, (await LoginAsync(client, "SecondAdmin")).Account.Role);
        Assert.Equal(AccountRole.Player, (await LoginAsync(client, "NotListed")).Account.Role);
    }

    [Fact]
    public async Task Bootstrap_promotes_an_existing_Player_on_its_next_login()
    {
        await using (var before = await StartAsync(DevLoginOn))
        {
            Assert.Equal(AccountRole.Player, (await LoginAsync(before.CreateClient(), "LateAdmin")).Account.Role);
        }

        var settings = new Dictionary<string, string?>(DevLoginOn) { ["Auth:BootstrapAdmins:0"] = "LateAdmin" };
        await using var after = await StartAsync(settings, resetAccounts: false);
        Assert.Equal(AccountRole.Admin, (await LoginAsync(after.CreateClient(), "LateAdmin")).Account.Role);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_bootstrap_admins_nobody_is_promoted(bool emptyEntry)
    {
        var settings = new Dictionary<string, string?>(DevLoginOn);
        if (emptyEntry)
        {
            settings["Auth:BootstrapAdmins:0"] = "";
        }
        await using var factory = await StartAsync(settings);
        var client = factory.CreateClient();

        Assert.Equal(AccountRole.Player, (await LoginAsync(client, "Hopeful")).Account.Role);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        Assert.False(await db.Accounts.AnyAsync(a => a.Role == AccountRole.Admin));
    }

    [Fact]
    public async Task Admin_lists_every_account_with_its_role_by_name()
    {
        await using var factory = await StartAsync(AdminSettings("TheAdmin"));
        var client = factory.CreateClient();
        var admin = await LoginAsync(client, "TheAdmin");
        var player = await LoginAsync(client, "bPlayer");
        var moderator = await LoginAsync(client, "Cmod");
        await SetRoleInDatabaseAsync(factory, moderator.Account.Id, AccountRole.Moderator);

        var response = await SendAsync(client, HttpMethod.Get, "/accounts", admin.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var accounts = await response.Content.ReadFromJsonAsync<AccountResponse[]>();
        Assert.NotNull(accounts);
        Assert.Equal(
            [("bPlayer", AccountRole.Player), ("Cmod", AccountRole.Moderator), ("TheAdmin", AccountRole.Admin)],
            accounts.Select(a => (a.Name, a.Role)).ToArray());
        Assert.Equal(player.Account.Id, accounts[0].Id);
    }

    [Theory]
    [InlineData(AccountRole.Player)]
    [InlineData(AccountRole.Moderator)]
    [InlineData(AccountRole.Dev)]
    public async Task Non_admins_get_403_on_admin_endpoints(AccountRole role)
    {
        await using var factory = await StartAsync(AdminSettings("TheAdmin"));
        var client = factory.CreateClient();
        var admin = await LoginAsync(client, "TheAdmin");
        var caller = await LoginAsync(client, "Caller");
        await SetRoleInDatabaseAsync(factory, caller.Account.Id, role);

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(client, HttpMethod.Get, "/accounts", caller.Token)).StatusCode);
        var put = await SendAsync(client, HttpMethod.Put, $"/accounts/{admin.Account.Id}/role", caller.Token, new { role = "Player" });
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        var selfPromote = await SendAsync(client, HttpMethod.Put, $"/accounts/{caller.Account.Id}/role", caller.Token, new { role = "Admin" });
        Assert.Equal(HttpStatusCode.Forbidden, selfPromote.StatusCode);

        Assert.Equal(role, await RoleInDatabaseAsync(factory, caller.Account.Id));
        Assert.Equal(AccountRole.Admin, await RoleInDatabaseAsync(factory, admin.Account.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("Bearer malformed!!")]
    public async Task Admin_endpoints_return_401_without_a_valid_session(string? authorization)
    {
        await using var factory = await StartAsync(AdminSettings("TheAdmin"));
        var client = factory.CreateClient();
        var admin = await LoginAsync(client, "TheAdmin");

        foreach (var (method, path) in new[] { (HttpMethod.Get, "/accounts"), (HttpMethod.Put, $"/accounts/{admin.Account.Id}/role") })
        {
            var request = new HttpRequestMessage(method, path);
            if (method == HttpMethod.Put)
            {
                request.Content = JsonContent.Create(new { role = "Player" });
            }
            if (authorization is not null)
            {
                request.Headers.TryAddWithoutValidation("Authorization", authorization);
            }
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        }
        Assert.Equal(AccountRole.Admin, await RoleInDatabaseAsync(factory, admin.Account.Id));
    }

    [Theory]
    [InlineData(AccountRole.Moderator)]
    [InlineData(AccountRole.Dev)]
    [InlineData(AccountRole.Admin)]
    [InlineData(AccountRole.Player)]
    public async Task Admin_changes_a_role_and_it_applies_to_live_sessions_at_once(AccountRole newRole)
    {
        await using var factory = await StartAsync(AdminSettings("TheAdmin"));
        var client = factory.CreateClient();
        var admin = await LoginAsync(client, "TheAdmin");
        var target = await LoginAsync(client, "Target");

        var response = await SendAsync(client, HttpMethod.Put, $"/accounts/{target.Account.Id}/role", admin.Token, new { role = newRole.ToString() });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changed = await response.Content.ReadFromJsonAsync<AccountResponse>();
        Assert.Equal(target.Account.Id, changed!.Id);
        Assert.Equal(newRole, changed.Role);
        Assert.Equal(newRole, await RoleInDatabaseAsync(factory, target.Account.Id));
        var me = await (await SendAsync(client, HttpMethod.Get, "/accounts/me", target.Token)).Content.ReadFromJsonAsync<AccountResponse>();
        Assert.Equal(newRole, me!.Role);
        var expected = newRole == AccountRole.Admin ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
        Assert.Equal(expected, (await SendAsync(client, HttpMethod.Get, "/accounts", target.Token)).StatusCode);
    }

    [Fact]
    public async Task A_demoted_Admin_loses_admin_access_at_once()
    {
        await using var factory = await StartAsync(AdminSettings("AdminOne", "AdminTwo"));
        var client = factory.CreateClient();
        var one = await LoginAsync(client, "AdminOne");
        var two = await LoginAsync(client, "AdminTwo");

        var response = await SendAsync(client, HttpMethod.Put, $"/accounts/{two.Account.Id}/role", one.Token, new { role = "Dev" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(client, HttpMethod.Get, "/accounts", two.Token)).StatusCode);
    }

    [Fact]
    public async Task Changing_the_role_of_an_unknown_account_returns_404()
    {
        await using var factory = await StartAsync(AdminSettings("TheAdmin"));
        var client = factory.CreateClient();
        var admin = await LoginAsync(client, "TheAdmin");

        var response = await SendAsync(client, HttpMethod.Put, $"/accounts/{Guid.NewGuid()}/role", admin.Token, new { role = "Dev" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("{\"role\":\"Superuser\"}", "application/json")]
    [InlineData("{\"role\":\"admin\"}", "application/json")]
    [InlineData("{\"role\":\"ADMIN\"}", "application/json")]
    [InlineData("{\"role\":\" Admin\"}", "application/json")]
    [InlineData("{\"role\":\"\"}", "application/json")]
    [InlineData("{\"role\":3}", "application/json")]
    [InlineData("{\"role\":99}", "application/json")]
    [InlineData("{\"role\":true}", "application/json")]
    [InlineData("{\"role\":null}", "application/json")]
    [InlineData("{}", "application/json")]
    [InlineData("null", "application/json")]
    [InlineData("[\"Admin\"]", "application/json")]
    [InlineData("{\"role\":", "application/json")]
    [InlineData("", "application/json")]
    [InlineData("role=Admin", "text/plain")]
    public async Task An_invalid_role_change_returns_a_400_problem_and_changes_nothing(string body, string contentType)
    {
        await using var factory = await StartAsync(AdminSettings("TheAdmin"));
        var client = factory.CreateClient();
        var admin = await LoginAsync(client, "TheAdmin");
        var target = await LoginAsync(client, "Target");

        var request = new HttpRequestMessage(HttpMethod.Put, $"/accounts/{target.Account.Id}/role")
        {
            Content = new StringContent(body, null, contentType),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admin.Token);
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("role", out _));
        Assert.Equal(AccountRole.Player, await RoleInDatabaseAsync(factory, target.Account.Id));
    }

    [Fact]
    public async Task The_last_Admin_cannot_be_demoted()
    {
        await using var factory = await StartAsync(AdminSettings("OnlyAdmin"));
        var client = factory.CreateClient();
        var admin = await LoginAsync(client, "OnlyAdmin");

        var response = await SendAsync(client, HttpMethod.Put, $"/accounts/{admin.Account.Id}/role", admin.Token, new { role = "Player" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(AccountRole.Admin, await RoleInDatabaseAsync(factory, admin.Account.Id));
        var keep = await SendAsync(client, HttpMethod.Put, $"/accounts/{admin.Account.Id}/role", admin.Token, new { role = "Admin" });
        Assert.Equal(HttpStatusCode.OK, keep.StatusCode);
    }

    [Fact]
    public async Task With_two_Admins_one_can_be_demoted_but_not_the_second()
    {
        await using var factory = await StartAsync(AdminSettings("AdminOne", "AdminTwo"));
        var client = factory.CreateClient();
        var one = await LoginAsync(client, "AdminOne");
        var two = await LoginAsync(client, "AdminTwo");

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Put, $"/accounts/{one.Account.Id}/role", two.Token, new { role = "Moderator" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, HttpMethod.Put, $"/accounts/{two.Account.Id}/role", two.Token, new { role = "Moderator" })).StatusCode);
        Assert.Equal(AccountRole.Admin, await RoleInDatabaseAsync(factory, two.Account.Id));
    }

    [Fact]
    public async Task Two_Admins_demoting_each_other_at_once_leave_one_Admin()
    {
        await using var factory = await StartAsync(DevLoginOn);
        var client = factory.CreateClient();
        var one = await LoginAsync(client, "RaceOne");
        var two = await LoginAsync(client, "RaceTwo");

        for (var round = 0; round < 20; round++)
        {
            await SetRoleInDatabaseAsync(factory, one.Account.Id, AccountRole.Admin);
            await SetRoleInDatabaseAsync(factory, two.Account.Id, AccountRole.Admin);

            var results = await Task.WhenAll(
                SendAsync(client, HttpMethod.Put, $"/accounts/{two.Account.Id}/role", one.Token, new { role = "Player" }),
                SendAsync(client, HttpMethod.Put, $"/accounts/{one.Account.Id}/role", two.Token, new { role = "Player" }));

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
            Assert.Equal(1, await db.Accounts.CountAsync(a => a.Role == AccountRole.Admin));
            Assert.Contains(results, r => r.StatusCode == HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task The_contract_marks_the_admin_endpoints_as_needing_a_session()
    {
        await using var factory = new BackendFactory();
        using var document = JsonDocument.Parse(await factory.CreateClient().GetStringAsync("/openapi/v1.json"));
        var paths = document.RootElement.GetProperty("paths");

        foreach (var (path, method) in new[] { ("/accounts", "get"), ("/accounts/{id}/role", "put"), ("/accounts/me", "get") })
        {
            var security = paths.GetProperty(path).GetProperty(method).GetProperty("security");
            Assert.Contains(security.EnumerateArray(), s => s.TryGetProperty(SessionAuthenticationHandler.SchemeName, out _));
        }
        Assert.False(paths.GetProperty("/health").GetProperty("get").TryGetProperty("security", out _));
    }

    private static Dictionary<string, string?> AdminSettings(params string[] names)
    {
        var settings = new Dictionary<string, string?>(DevLoginOn);
        for (var i = 0; i < names.Length; i++)
        {
            settings[$"Auth:BootstrapAdmins:{i}"] = names[i];
        }
        return settings;
    }

    // Tests in this class share one database; each starts with no accounts so Admin counts are known.
    private async Task<BackendFactory> StartAsync(IReadOnlyDictionary<string, string?> settings, bool resetAccounts = true)
    {
        var factory = new BackendFactory(postgres.ConnectionString, settings);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        await db.Database.MigrateAsync();
        if (resetAccounts)
        {
            await db.Accounts.ExecuteDeleteAsync();
        }
        return factory;
    }

    private static async Task SetRoleInDatabaseAsync(BackendFactory factory, Guid accountId, AccountRole role)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        await db.Accounts.Where(a => a.Id == accountId).ExecuteUpdateAsync(a => a.SetProperty(x => x.Role, role));
    }

    private static async Task<AccountRole> RoleInDatabaseAsync(BackendFactory factory, Guid accountId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        return await db.Accounts.Where(a => a.Id == accountId).Select(a => a.Role).SingleAsync();
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/auth/dev-login", new DevLoginRequest(name));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        return client.SendAsync(request);
    }
}
