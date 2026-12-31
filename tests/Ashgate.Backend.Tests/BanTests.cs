using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ashgate.Backend.Accounts;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Characters;
using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ashgate.Backend.Tests;

// The test class shares one database, so every test uses fresh random names.
public sealed class BanTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string ServerKey = "test-server-key-0123456789abcdef0123456789abcdef";
    private readonly TestClock _clock = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_ban_refuses_login_live_sessions_and_the_session_check_at_once(bool forGood)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var moderator = await NewUserAsync(factory, client, AccountRole.Moderator);
        var player = await NewUserAsync(factory, client);
        DateTimeOffset? until = forGood ? null : _clock.GetUtcNow().AddHours(1);

        var response = await BanAsync(client, moderator, player.Character, until, "  Cheating ");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(["characterName", "reason", "until"],
            JsonSerializer.Deserialize<JsonElement>(body).EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(new BanResponse(player.Character, until, "Cheating"), JsonSerializer.Deserialize<BanResponse>(body, JsonSerializerOptions.Web));
        await AssertBannedAsync(await LoginAsync(client, player.Name), until, "Cheating");
        await AssertBannedAsync(await CheckAsync(client, player.Token), until, "Cheating");
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Get, "/accounts/me", player.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Get, "/characters", player.Token)).StatusCode);

        var stored = (await StoredBanAsync(factory, player))!;
        Assert.Equal((moderator.AccountId, _clock.GetUtcNow()), (stored.BannedByAccountId, stored.CreatedAt));
        // Nobody else is affected.
        Assert.Equal(HttpStatusCode.OK, (await CheckAsync(client, moderator.Token)).StatusCode);
    }

    [Fact]
    public async Task A_ban_ends_at_its_end_time_and_not_before()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var moderator = await NewUserAsync(factory, client, AccountRole.Moderator);
        var player = await NewUserAsync(factory, client);
        Assert.Equal(HttpStatusCode.OK, (await BanAsync(client, moderator, player.Character, _clock.GetUtcNow().AddHours(1))).StatusCode);

        _clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(HttpStatusCode.Forbidden, (await LoginAsync(client, player.Name)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CheckAsync(client, player.Token)).StatusCode);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await AssertCanPlayAsync(client, player);
        Assert.Equal(HttpStatusCode.NotFound, (await UnbanAsync(client, moderator, player.Character)).StatusCode);
    }

    [Fact]
    public async Task An_unban_lets_the_account_back_in_and_a_second_one_is_a_404()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var moderator = await NewUserAsync(factory, client, AccountRole.Moderator);
        var player = await NewUserAsync(factory, client);
        await BanAsync(client, moderator, player.Character, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await LoginAsync(client, player.Name)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await UnbanAsync(client, moderator, player.Character.ToUpperInvariant())).StatusCode);

        await AssertCanPlayAsync(client, player);
        Assert.Equal(HttpStatusCode.NotFound, (await UnbanAsync(client, moderator, player.Character)).StatusCode);
    }

    [Fact]
    public async Task Banning_again_replaces_the_ban()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var moderator = await NewUserAsync(factory, client, AccountRole.Moderator);
        var admin = await NewUserAsync(factory, client, AccountRole.Admin);
        var player = await NewUserAsync(factory, client);
        await BanAsync(client, moderator, player.Character, null, "First");
        var until = _clock.GetUtcNow().AddDays(1);

        Assert.Equal(HttpStatusCode.OK, (await BanAsync(client, admin, player.Character, until)).StatusCode);

        await AssertBannedAsync(await LoginAsync(client, player.Name), until, null);
        Assert.Equal(admin.AccountId, (await StoredBanAsync(factory, player))!.BannedByAccountId);
    }

    [Fact]
    public async Task Every_ban_stays_in_the_accounts_history_with_who_set_and_closed_it()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var moderator = await NewUserAsync(factory, client, AccountRole.Moderator);
        var admin = await NewUserAsync(factory, client, AccountRole.Admin);
        var player = await NewUserAsync(factory, client);
        var start = _clock.GetUtcNow();
        DateTimeOffset At(int hours) => start.AddHours(hours);

        Assert.Equal(HttpStatusCode.OK, (await BanAsync(client, admin, player.Character, null, "First")).StatusCode);
        _clock.Advance(TimeSpan.FromHours(1));
        // A Moderator may also replace and lift a ban an Admin set.
        Assert.Equal(HttpStatusCode.OK, (await BanAsync(client, moderator, player.Character, At(5), "Second")).StatusCode);
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(HttpStatusCode.NoContent, (await UnbanAsync(client, admin, player.Character)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await BanAsync(client, moderator, player.Character, At(3), "Third")).StatusCode);
        // The third runs out by itself.
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(HttpStatusCode.NotFound, (await UnbanAsync(client, moderator, player.Character)).StatusCode);
        await AssertCanPlayAsync(client, player);
        // A new ban closes the one that ran out.
        Assert.Equal(HttpStatusCode.OK, (await BanAsync(client, admin, player.Character, null, "Fourth")).StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var history = await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().AccountBans.AsNoTracking()
            .Where(b => b.AccountId == player.AccountId).OrderBy(b => b.CreatedAt).ToArrayAsync();
        Assert.Equal(
            [
                ("First", null, admin.AccountId, At(0), At(1), moderator.AccountId),
                ("Second", At(5), moderator.AccountId, At(1), At(2), admin.AccountId),
                ("Third", At(3), moderator.AccountId, At(2), At(4), admin.AccountId),
                ("Fourth", null, admin.AccountId, At(4), null, null),
            ],
            history.Select(b => (b.Reason!, b.Until, b.BannedByAccountId, b.CreatedAt, b.ClosedAt, b.ClosedByAccountId)));
    }

    [Theory]
    [InlineData(AccountRole.Moderator, AccountRole.Moderator, false)]
    [InlineData(AccountRole.Moderator, AccountRole.Dev, false)]
    [InlineData(AccountRole.Moderator, AccountRole.Admin, false)]
    [InlineData(AccountRole.Admin, AccountRole.Player, true)]
    [InlineData(AccountRole.Admin, AccountRole.Moderator, true)]
    [InlineData(AccountRole.Admin, AccountRole.Dev, true)]
    [InlineData(AccountRole.Admin, AccountRole.Admin, false)]
    [InlineData(AccountRole.Player, AccountRole.Player, false)]
    [InlineData(AccountRole.Dev, AccountRole.Player, false)]
    public async Task Who_may_ban_and_unban_whom(AccountRole caller, AccountRole target, bool allowed)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var by = await NewUserAsync(factory, client, caller);
        var whom = await NewUserAsync(factory, client, target);

        var ban = await BanAsync(client, by, whom.Character, null);
        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, ban.StatusCode);
        Assert.Equal(allowed, await StoredBanAsync(factory, whom) is not null);

        if (!allowed)
        {
            // Stored directly, so the unban has something it must not remove.
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
            db.AccountBans.Add(new AccountBan { AccountId = whom.AccountId, CreatedAt = _clock.GetUtcNow() });
            await db.SaveChangesAsync();
        }
        Assert.Equal(allowed ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden, (await UnbanAsync(client, by, whom.Character)).StatusCode);
        Assert.Equal(!allowed, await StoredBanAsync(factory, whom) is not null);
    }

    [Fact]
    public async Task A_game_server_and_an_anonymous_caller_cannot_ban_or_unban()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var player = await NewUserAsync(factory, client);

        foreach (var key in new[] { ServerKey, null })
        {
            foreach (var method in new[] { HttpMethod.Put, HttpMethod.Delete })
            {
                var request = new HttpRequestMessage(method, $"/accounts/bans/{player.Character}") { Content = JsonContent.Create(new { until = (string?)null }) };
                if (key is not null)
                {
                    request.Headers.Add(GameServerAuthenticationHandler.HeaderName, key);
                }
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(request)).StatusCode);
            }
        }
        Assert.Null(await StoredBanAsync(factory, player));
    }

    [Theory]
    [InlineData("{}", "body")]
    [InlineData("""{"reason":"no end given"}""", "body")]
    [InlineData("""{"until":"tomorrow"}""", "body")]
    [InlineData("null", "body")]
    [InlineData("""{"until":null,"reason":"\ud800"}""", "body")]
    [InlineData("not json", "body")]
    [InlineData("""{"until":"2026-12-12T12:00:00Z"}""", "until")]
    [InlineData("""{"until":"2027-01-01T12:00:00"}""", "until")]
    [InlineData("""{"until":"2026-12-12T13:59:59+02:00"}""", "until")]
    [InlineData("""{"until":null,"reason":"a\u0000b"}""", "reason")]
    [InlineData("""{"until":null,"reason":"a\nb"}""", "reason")]
    public async Task An_invalid_ban_returns_a_400_problem_and_changes_nothing(string body, string errorKey)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var moderator = await NewUserAsync(factory, client, AccountRole.Moderator);
        var player = await NewUserAsync(factory, client);

        await AssertInvalidAsync(await SendAsync(client, HttpMethod.Put, $"/accounts/bans/{player.Character}", moderator.Token,
            new StringContent(body, null, "application/json")), errorKey);
        Assert.Null(await StoredBanAsync(factory, player));
    }

    [Fact]
    public async Task A_reason_of_200_characters_is_stored_and_one_of_201_refused()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var moderator = await NewUserAsync(factory, client, AccountRole.Moderator);
        var player = await NewUserAsync(factory, client);

        await AssertInvalidAsync(await BanAsync(client, moderator, player.Character, null, new string('x', 201)), "reason");
        Assert.Null(await StoredBanAsync(factory, player));
        Assert.Equal(HttpStatusCode.OK, (await BanAsync(client, moderator, player.Character, null, new string('x', 200))).StatusCode);
        Assert.Equal(200, (await StoredBanAsync(factory, player))!.Reason!.Length);
    }

    [Fact]
    public async Task An_end_with_another_offset_is_stored_as_the_same_moment()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var moderator = await NewUserAsync(factory, client, AccountRole.Moderator);
        var player = await NewUserAsync(factory, client);

        var response = await SendAsync(client, HttpMethod.Put, $"/accounts/bans/{player.Character}", moderator.Token,
            JsonContent.Create(new { until = "2027-01-01T12:00:00+02:00" }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero), (await StoredBanAsync(factory, player))!.Until);
    }

    [Theory]
    [InlineData("Nobody_here")]
    [InlineData("no-such-name-and-far-too-long")]
    public async Task An_unknown_character_is_a_404_problem(string name)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var moderator = await NewUserAsync(factory, client, AccountRole.Moderator);

        foreach (var response in new[] { await BanAsync(client, moderator, name, null), await UnbanAsync(client, moderator, name) })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("No such character.", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task A_banned_account_cannot_become_Admin_until_it_is_unbanned()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var admin = await NewUserAsync(factory, client, AccountRole.Admin);
        var player = await NewUserAsync(factory, client);
        await BanAsync(client, admin, player.Character, null);
        Task<HttpResponseMessage> SetRole(AccountRole role) =>
            SendAsync(client, HttpMethod.Put, $"/accounts/{player.AccountId}/role", admin.Token, JsonContent.Create(new RoleChangeRequest(role)));

        Assert.Equal(HttpStatusCode.Conflict, (await SetRole(AccountRole.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetRole(AccountRole.Dev)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await UnbanAsync(client, admin, player.Character)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetRole(AccountRole.Admin)).StatusCode);
    }

    [Fact]
    public async Task The_bootstrap_does_not_make_a_banned_account_Admin()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var moderator = await NewUserAsync(factory, client, AccountRole.Moderator);
        var player = await NewUserAsync(factory, client);
        await BanAsync(client, moderator, player.Character, null);

        await using var bootstrapping = await StartAsync(new() { ["Auth:BootstrapAdmins:0"] = player.Name });
        Assert.Equal(HttpStatusCode.Forbidden, (await LoginAsync(bootstrapping.CreateClient(), player.Name)).StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Accounts.AsNoTracking().SingleAsync(a => a.Id == player.AccountId);
        Assert.Equal(AccountRole.Player, stored.Role);
    }

    [Fact]
    public async Task A_ban_landing_during_a_bootstrap_login_still_keeps_the_account_from_becoming_Admin()
    {
        await using var factory = await StartAsync();
        var player = await NewUserAsync(factory, factory.CreateClient());
        await using var bootstrapping = await StartAsync(new() { ["Auth:BootstrapAdmins:0"] = player.Name });
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        // Its own connection: PostgreSQL shows a transaction the same activity snapshot until it ends.
        await using var watchScope = factory.Services.CreateAsyncScope();
        var watch = watchScope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        Task<HttpResponseMessage> login;
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Accounts\" WHERE \"Id\" = {player.AccountId} FOR UPDATE");
            db.AccountBans.Add(new AccountBan { AccountId = player.AccountId, CreatedAt = _clock.GetUtcNow() });
            await db.SaveChangesAsync();
            login = LoginAsync(bootstrapping.CreateClient(), player.Name);
            // The login has read the account without a ban once it waits for the row.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (await watch.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync(timeout.Token) == 0)
            {
                await Task.Delay(20, timeout.Token);
            }
            await transaction.CommitAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await login).StatusCode);
        Assert.Equal(AccountRole.Player, (await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == player.AccountId)).Role);
    }

    private sealed record User(Guid AccountId, string Name, string Token, string Character);

    private static async Task AssertBannedAsync(HttpResponseMessage response, DateTimeOffset? until, string? reason)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Account banned.", body.GetProperty("title").GetString());
        var end = body.GetProperty("bannedUntil");
        Assert.Equal(until, end.ValueKind == JsonValueKind.Null ? null : end.GetDateTimeOffset());
        Assert.Equal(reason, body.GetProperty("reason").GetString());
    }

    private static async Task AssertInvalidAsync(HttpResponseMessage response, string errorKey)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty(errorKey, out _));
    }

    private static async Task AssertCanPlayAsync(HttpClient client, User user)
    {
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, user.Name)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CheckAsync(client, user.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/accounts/me", user.Token)).StatusCode);
    }

    private static string NewName() => "n" + Guid.NewGuid().ToString("N")[..11];

    private async Task<BackendFactory> StartAsync(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>(extra ?? [])
        {
            ["Auth:DevLogin:Enabled"] = "true",
            ["GameServers:Keys:0"] = ServerKey,
        };
        var factory = new BackendFactory(postgres.ConnectionString, settings, _clock);
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Database.MigrateAsync();
        return factory;
    }

    private static async Task<User> NewUserAsync(BackendFactory factory, HttpClient client, AccountRole role = AccountRole.Player)
    {
        var login = (await (await LoginAsync(client, NewName())).Content.ReadFromJsonAsync<LoginResponse>())!;
        var character = NewName();
        var created = await SendAsync(client, HttpMethod.Post, "/characters", login.Token, JsonContent.Create(new CreateCharacterRequest(character, CharacterClass.Warrior)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Accounts
            .Where(a => a.Id == login.Account.Id)
            .ExecuteUpdateAsync(a => a.SetProperty(x => x.Role, role));
        return new User(login.Account.Id, login.Account.Name, login.Token, character);
    }

    private static async Task<AccountBan?> StoredBanAsync(BackendFactory factory, User user)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().AccountBans.AsNoTracking()
            .SingleOrDefaultAsync(b => b.AccountId == user.AccountId && b.ClosedAt == null);
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string name) =>
        client.PostAsJsonAsync("/auth/dev-login", new DevLoginRequest(name));

    private static Task<HttpResponseMessage> BanAsync(HttpClient client, User by, string character, DateTimeOffset? until, string? reason = null) =>
        SendAsync(client, HttpMethod.Put, $"/accounts/bans/{character}", by.Token, JsonContent.Create(new BanRequest(until?.UtcDateTime, reason)));

    private static Task<HttpResponseMessage> UnbanAsync(HttpClient client, User by, string character) =>
        SendAsync(client, HttpMethod.Delete, $"/accounts/bans/{character}", by.Token);

    private static Task<HttpResponseMessage> CheckAsync(HttpClient client, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/auth/session-check") { Content = JsonContent.Create(new SessionCheckRequest(token)) };
        request.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string token, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }
}
