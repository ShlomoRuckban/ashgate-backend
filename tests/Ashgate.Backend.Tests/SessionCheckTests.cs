using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Characters;
using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ashgate.Backend.Tests;

// The test class shares one database, so every test uses fresh random names.
public sealed class SessionCheckTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string ServerKey = "test-server-key-0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task A_live_session_gives_the_accounts_id_name_and_role_and_nothing_else()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var login = await LoginAsync(client);

        var response = await CheckAsync(client, login.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["accountId", "name", "role"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(login.Account.Id, body.GetProperty("accountId").GetGuid());
        Assert.Equal(login.Account.Name, body.GetProperty("name").GetString());
        Assert.Equal("Player", body.GetProperty("role").GetString());
    }

    [Fact]
    public async Task A_role_change_shows_in_the_next_check()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var login = await LoginAsync(client);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Accounts
                .Where(a => a.Id == login.Account.Id)
                .ExecuteUpdateAsync(a => a.SetProperty(x => x.Role, AccountRole.Moderator));
        }

        var check = await (await CheckAsync(client, login.Token)).Content.ReadFromJsonAsync<SessionCheckResponse>();

        Assert.Equal(new SessionCheckResponse(login.Account.Id, login.Account.Name, AccountRole.Moderator), check);
    }

    [Theory]
    [InlineData("")]
    [InlineData("malformed!!")]
    [InlineData("c2hvcnQ")]
    public async Task A_malformed_token_returns_a_404_problem(string token)
    {
        await using var factory = await StartAsync();

        await AssertNoSessionAsync(await CheckAsync(factory.CreateClient(), token), token);
    }

    [Fact]
    public async Task Unknown_and_logged_out_tokens_return_a_404_problem()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var unknown = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await AssertNoSessionAsync(await CheckAsync(client, unknown), unknown);

        var login = await LoginAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await CheckAsync(client, login.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsPlayerAsync(client, HttpMethod.Post, "/auth/logout", login.Token)).StatusCode);
        await AssertNoSessionAsync(await CheckAsync(client, login.Token), login.Token);
    }

    [Fact]
    public async Task A_check_neither_ends_nor_extends_the_session()
    {
        var clock = new TestClock();
        await using var factory = await StartAsync(clock);
        var client = factory.CreateClient();
        var login = await LoginAsync(client);

        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(HttpStatusCode.OK, (await CheckAsync(client, login.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsPlayerAsync(client, HttpMethod.Get, "/accounts/me", login.Token)).StatusCode);

        clock.Advance(TimeSpan.FromMinutes(1));
        await AssertNoSessionAsync(await CheckAsync(client, login.Token), login.Token);
    }

    [Theory]
    [InlineData("{}", "application/json")]
    [InlineData("""{"token":null}""", "application/json")]
    [InlineData("""{"token":5}""", "application/json")]
    [InlineData("null", "application/json")]
    [InlineData("not json", "application/json")]
    [InlineData("""{"token":"recognisable-token"}""", "text/plain")]
    public async Task A_bad_body_returns_a_400_problem(string body, string contentType)
    {
        await using var factory = await StartAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, "/auth/session-check") { Content = new StringContent(body, null, contentType) };
        request.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);

        var response = await factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("recognisable-token", await response.Content.ReadAsStringAsync());
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("body", out _));
    }

    [Fact]
    public async Task Only_a_game_server_may_check_a_session()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var login = await LoginAsync(client);

        Assert.Equal(HttpStatusCode.Unauthorized, (await CheckAsync(client, login.Token, serverKey: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CheckAsync(client, login.Token, serverKey: "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendAsPlayerAsync(client, HttpMethod.Post, "/auth/session-check", login.Token, new { token = login.Token })).StatusCode);
    }

    [Fact]
    public async Task A_servers_character_read_names_the_owner_the_check_returned()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var owner = await LoginAsync(client);
        var other = await LoginAsync(client);
        var created = await SendAsPlayerAsync(client, HttpMethod.Post, "/characters", owner.Token, new CreateCharacterRequest(NewName(), CharacterClass.Warrior));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<CharacterResponse>())!.Id;

        var read = new HttpRequestMessage(HttpMethod.Get, $"/characters/{id}");
        read.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);
        var character = (await (await client.SendAsync(read)).Content.ReadFromJsonAsync<CharacterResponse>())!;
        var ownerCheck = (await (await CheckAsync(client, owner.Token)).Content.ReadFromJsonAsync<SessionCheckResponse>())!;
        var otherCheck = (await (await CheckAsync(client, other.Token)).Content.ReadFromJsonAsync<SessionCheckResponse>())!;

        Assert.Equal(owner.Account.Id, character.AccountId);
        Assert.Equal(ownerCheck.AccountId, character.AccountId);
        Assert.NotEqual(otherCheck.AccountId, character.AccountId);
    }

    private static async Task AssertNoSessionAsync(HttpResponseMessage response, string token)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("No such session.", body);
        if (token.Length > 0)
        {
            Assert.DoesNotContain(token, body);
        }
    }

    // 12 characters, the longest valid character name; also a valid account name.
    private static string NewName() => "n" + Guid.NewGuid().ToString("N")[..11];

    private async Task<BackendFactory> StartAsync(TimeProvider? clock = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Auth:DevLogin:Enabled"] = "true",
            ["Auth:SessionLifetime"] = "01:00:00",
            ["GameServers:Keys:0"] = ServerKey,
        };
        var factory = new BackendFactory(postgres.ConnectionString, settings, clock);
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Database.MigrateAsync();
        return factory;
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/auth/dev-login", new DevLoginRequest(NewName()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
    }

    private static Task<HttpResponseMessage> CheckAsync(HttpClient client, string token, string? serverKey = ServerKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/auth/session-check") { Content = JsonContent.Create(new { token }) };
        if (serverKey is not null)
        {
            request.Headers.Add(GameServerAuthenticationHandler.HeaderName, serverKey);
        }
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> SendAsPlayerAsync(HttpClient client, HttpMethod method, string path, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }
}
