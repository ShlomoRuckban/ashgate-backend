using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Ashgate.Backend.Accounts;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ashgate.Backend.Tests;

public sealed class AuthTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Dictionary<string, string?> DevLoginOn = new() { ["Auth:DevLogin:Enabled"] = "true" };

    [Fact]
    public async Task First_dev_login_creates_the_account_and_later_logins_reuse_it_ignoring_case()
    {
        await using var factory = await StartAsync(DevLoginOn);
        var client = factory.CreateClient();

        var first = await LoginAsync(client, "Alice_1");
        var second = await LoginAsync(client, "Alice_1");
        var otherCase = await LoginAsync(client, "aLICE_1");

        Assert.Equal("Alice_1", first.Account.Name);
        Assert.Equal(first.Account.Id, second.Account.Id);
        Assert.Equal(first.Account.Id, otherCase.Account.Id);
        Assert.Equal("Alice_1", otherCase.Account.Name);
        Assert.NotEqual(first.Token, second.Token);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        Assert.Equal(1, await db.Accounts.CountAsync(a => a.NameKey == "alice_1"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("abcdefghijklmnopq")]
    [InlineData("has space")]
    [InlineData("dash-name")]
    [InlineData("héllo")]
    [InlineData("名前名前")]
    public async Task Dev_login_rejects_names_that_break_the_rules_with_400(string? name)
    {
        await using var factory = await StartAsync(DevLoginOn);
        var response = await factory.CreateClient().PostAsJsonAsync("/auth/dev-login", new DevLoginRequest(name));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"name\"", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("abcdefghijklmnop")]
    [InlineData("Under_Score_09")]
    public async Task Dev_login_accepts_names_at_the_edges_of_the_rules(string name)
    {
        await using var factory = await StartAsync(DevLoginOn);
        var login = await LoginAsync(factory.CreateClient(), name);
        Assert.Equal(name, login.Account.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dev_login_returns_404_when_disabled_or_not_set(bool explicitlyFalse)
    {
        var settings = explicitlyFalse ? new Dictionary<string, string?> { ["Auth:DevLogin:Enabled"] = "false" } : [];
        await using var factory = await StartAsync(settings);
        var response = await factory.CreateClient().PostAsJsonAsync("/auth/dev-login", new DevLoginRequest("Valid_Name"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("{not json", "application/json")]
    [InlineData("", "application/json")]
    [InlineData("name=Valid_Name", "text/plain")]
    public async Task Disabled_dev_login_returns_404_even_for_a_bad_body(string body, string contentType)
    {
        await using var factory = await StartAsync(new Dictionary<string, string?>());
        var response = await factory.CreateClient().PostAsync("/auth/dev-login", new StringContent(body, null, contentType));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("{not json", "application/json")]
    [InlineData("", "application/json")]
    [InlineData("[1,2]", "application/json")]
    [InlineData("{\"name\":42}", "application/json")]
    [InlineData("name=Valid_Name", "text/plain")]
    public async Task Enabled_dev_login_returns_400_for_a_bad_body(string body, string contentType)
    {
        await using var factory = await StartAsync(DevLoginOn);
        var response = await factory.CreateClient().PostAsync("/auth/dev-login", new StringContent(body, null, contentType));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Enabled_dev_login_returns_400_for_an_unknown_charset()
    {
        await using var factory = await StartAsync(DevLoginOn);
        var content = new ByteArrayContent("{\"name\":\"Charset\"}"u8.ToArray());
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json; charset=unknown-x");
        var response = await factory.CreateClient().PostAsync("/auth/dev-login", content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Accounts_me_returns_the_account_for_a_valid_session()
    {
        await using var factory = await StartAsync(DevLoginOn);
        var client = factory.CreateClient();
        var login = await LoginAsync(client, "MeTester");

        var response = await SendAsync(client, HttpMethod.Get, "/accounts/me", login.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var account = await response.Content.ReadFromJsonAsync<AccountResponse>();
        Assert.Equal(login.Account.Id, account!.Id);
        Assert.Equal("MeTester", account.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not a token")]
    [InlineData("Basic dXNlcjpwYXNz")]
    public async Task Accounts_me_returns_401_without_a_usable_token(string? authorization)
    {
        await using var factory = await StartAsync(DevLoginOn);
        var request = new HttpRequestMessage(HttpMethod.Get, "/accounts/me");
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }
        var response = await factory.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Accounts_me_returns_401_for_a_wrong_token()
    {
        await using var factory = await StartAsync(DevLoginOn);
        var client = factory.CreateClient();
        await LoginAsync(client, "WrongToken");
        var wellFormedButUnknown = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Get, "/accounts/me", wellFormedButUnknown)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Get, "/accounts/me", "malformed!!")).StatusCode);
    }

    [Fact]
    public async Task Sessions_expire_after_the_configured_lifetime()
    {
        var clock = new TestClock();
        var settings = new Dictionary<string, string?>(DevLoginOn) { ["Auth:SessionLifetime"] = "01:00:00" };
        await using var factory = await StartAsync(settings, clock);
        var client = factory.CreateClient();
        var login = await LoginAsync(client, "Expiring");
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromHours(1), login.ExpiresAt);

        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/accounts/me", login.Token)).StatusCode);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Get, "/accounts/me", login.Token)).StatusCode);
    }

    [Fact]
    public async Task Sessions_last_7_days_by_default()
    {
        var clock = new TestClock();
        await using var factory = await StartAsync(DevLoginOn, clock);
        var login = await LoginAsync(factory.CreateClient(), "DefaultLife");
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromDays(7), login.ExpiresAt);
    }

    [Fact]
    public async Task Logout_revokes_only_that_session()
    {
        await using var factory = await StartAsync(DevLoginOn);
        var client = factory.CreateClient();
        var kept = await LoginAsync(client, "TwoSessions");
        var revoked = await LoginAsync(client, "TwoSessions");

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Post, "/auth/logout", revoked.Token)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Get, "/accounts/me", revoked.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Post, "/auth/logout", revoked.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/accounts/me", kept.Token)).StatusCode);
    }

    [Fact]
    public async Task Logout_without_a_session_returns_401()
    {
        await using var factory = await StartAsync(DevLoginOn);
        var response = await factory.CreateClient().PostAsync("/auth/logout", null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
    }

    [Fact]
    public async Task Only_the_hash_of_a_session_token_is_stored()
    {
        await using var factory = await StartAsync(DevLoginOn);
        var login = await LoginAsync(factory.CreateClient(), "HashOnly");

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        var stored = await db.Sessions.Where(s => s.AccountId == login.Account.Id).Select(s => s.TokenHash).SingleAsync();
        var tokenBytes = Base64Url.DecodeFromChars(login.Token);
        Assert.Equal(SHA256.HashData(tokenBytes), stored);
        Assert.NotEqual(tokenBytes, stored);
    }

    [Fact]
    public async Task Login_drops_the_accounts_expired_and_revoked_sessions()
    {
        var clock = new TestClock();
        var settings = new Dictionary<string, string?>(DevLoginOn) { ["Auth:SessionLifetime"] = "01:00:00" };
        await using var factory = await StartAsync(settings, clock);
        var client = factory.CreateClient();
        var revoked = await LoginAsync(client, "Cleanup");
        await SendAsync(client, HttpMethod.Post, "/auth/logout", revoked.Token);
        await LoginAsync(client, "Cleanup");
        clock.Advance(TimeSpan.FromHours(2));

        var current = await LoginAsync(client, "Cleanup");

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        Assert.Equal(1, await db.Sessions.CountAsync(s => s.AccountId == current.Account.Id));
    }

    private async Task<BackendFactory> StartAsync(IReadOnlyDictionary<string, string?> settings, TimeProvider? clock = null)
    {
        var factory = new BackendFactory(postgres.ConnectionString, settings, clock);
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Database.MigrateAsync();
        return factory;
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/auth/dev-login", new DevLoginRequest(name));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }
}
