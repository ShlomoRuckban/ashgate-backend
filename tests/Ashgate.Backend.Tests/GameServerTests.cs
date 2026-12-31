using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Characters;
using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Ashgate.Backend.Tests;

// The test class shares one database, so every test uses fresh random account and character names.
public sealed class GameServerTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly string ServerKey = NewKey();
    private static readonly string SecondServerKey = NewKey();

    [Fact]
    public async Task A_progress_write_with_a_valid_server_key_returns_200_and_is_stored()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);

        var response = await WriteProgressAsync(client, character.Id, new { level = 7, xp = 1234L, currency = 56L, version = character.Version }, ServerKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var written = (await response.Content.ReadFromJsonAsync<CharacterResponse>())!;
        Assert.Equal((7, 1234L, 56L), (written.Level, written.Xp, written.Currency));
        Assert.NotEqual(character.Version, written.Version);
        var stored = await StoredAsync(factory, character.Id);
        Assert.Equal((7, 1234L, 56L, written.Version), (stored.Level, stored.Xp, stored.Currency, stored.Version));
    }

    [Fact]
    public async Task A_progress_write_without_auth_returns_401_and_with_a_player_session_403()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (token, character) = await NewOwnedCharacterAsync(client);
        var body = new { level = 2, xp = 10L, currency = 1L, version = character.Version };

        var anonymous = await WriteProgressAsync(client, character.Id, body);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var asOwner = new HttpRequestMessage(HttpMethod.Put, $"/characters/{character.Id}/progress") { Content = JsonContent.Create(body) };
        asOwner.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(asOwner)).StatusCode);

        await AssertUnchangedAsync(factory, character);
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData("")]
    [InlineData("other-key-of-the-right-length-00000000000")]
    public async Task A_progress_write_with_a_wrong_server_key_returns_401(string key)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);

        var response = await WriteProgressAsync(client, character.Id, new { level = 2, xp = 0L, currency = 0L, version = character.Version }, key);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await AssertUnchangedAsync(factory, character);
    }

    [Fact]
    public async Task A_valid_key_with_extra_characters_or_sent_twice_returns_401()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);
        var body = new { level = 2, xp = 0L, currency = 0L, version = character.Version };

        Assert.Equal(HttpStatusCode.Unauthorized, (await WriteProgressAsync(client, character.Id, body, ServerKey + "x")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WriteProgressAsync(client, character.Id, body, ServerKey[..^1])).StatusCode);

        var twice = new HttpRequestMessage(HttpMethod.Put, $"/characters/{character.Id}/progress") { Content = JsonContent.Create(body) };
        twice.Headers.Add(GameServerAuthenticationHandler.HeaderName, [ServerKey, ServerKey]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(twice)).StatusCode);
        await AssertUnchangedAsync(factory, character);
    }

    [Fact]
    public async Task Every_configured_key_is_accepted()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);

        var first = await WriteProgressAsync(client, character.Id, new { level = 2, xp = 0L, currency = 0L, version = character.Version }, ServerKey);
        var version = (await first.Content.ReadFromJsonAsync<CharacterResponse>())!.Version;
        var second = await WriteProgressAsync(client, character.Id, new { level = 3, xp = 0L, currency = 0L, version }, SecondServerKey);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(3, (await StoredAsync(factory, character.Id)).Level);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_configured_keys_no_server_is_accepted(bool blankEntry)
    {
        var settings = blankEntry ? new Dictionary<string, string?> { ["GameServers:Keys:0"] = "" } : [];
        await using var factory = await StartAsync(settings, withKeys: false);
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await WriteProgressAsync(client, character.Id, new { level = 2, xp = 0L, currency = 0L, version = character.Version }, ServerKey)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadAsServerAsync(client, character.Id, ServerKey)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadAsServerAsync(client, character.Id, "")).StatusCode);
    }

    [Fact]
    public async Task A_reload_with_a_short_key_refuses_every_server_with_401_and_recovers_when_fixed()
    {
        var folder = Directory.CreateTempSubdirectory("ashgate-keys-");
        var file = Path.Combine(folder.FullName, "keys.json");
        try
        {
            await File.WriteAllTextAsync(file, KeyFile(SecondServerKey));
            await using var started = await StartAsync();
            await using var factory = started.WithWebHostBuilder(b => b.ConfigureAppConfiguration(c => c.AddJsonFile(file, optional: false, reloadOnChange: true)));
            var client = factory.CreateClient();
            var character = await NewCharacterAsync(client);
            Assert.Equal(HttpStatusCode.OK, (await ReadAsServerAsync(client, character.Id, ServerKey)).StatusCode);

            await File.WriteAllTextAsync(file, KeyFile("short"));
            var whileBroken = await WaitForReadStatusAsync(client, character.Id, HttpStatusCode.Unauthorized);
            var writeWhileBroken = await WriteProgressAsync(client, character.Id, new { level = 2, xp = 0L, currency = 0L, version = character.Version }, ServerKey);

            await File.WriteAllTextAsync(file, KeyFile(SecondServerKey));
            var afterFix = await WaitForReadStatusAsync(client, character.Id, HttpStatusCode.OK);

            Assert.Equal(HttpStatusCode.Unauthorized, whileBroken);
            Assert.Equal(HttpStatusCode.Unauthorized, writeWhileBroken.StatusCode);
            Assert.Equal(HttpStatusCode.OK, afterFix);
            using (var scope = factory.Services.CreateScope())
            {
                var stored = await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Characters.AsNoTracking().SingleAsync(c => c.Id == character.Id);
                Assert.Equal(character.Version, stored.Version);
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static string KeyFile(string key) => JsonSerializer.Serialize(new { GameServers = new { Keys = new Dictionary<string, string> { ["1"] = key } } });
    }

    [Fact]
    public async Task A_bad_key_config_is_logged_once_per_change_not_on_every_request_and_never_logs_a_key()
    {
        var folder = Directory.CreateTempSubdirectory("ashgate-keys-");
        var file = Path.Combine(folder.FullName, "keys.json");
        var logs = new ListLoggerProvider();
        try
        {
            await File.WriteAllTextAsync(file, KeyFile(SecondServerKey));
            await using var started = await StartAsync();
            await using var factory = started.WithWebHostBuilder(b => b
                .ConfigureAppConfiguration(c => c.AddJsonFile(file, optional: false, reloadOnChange: true))
                .ConfigureLogging(l => l.AddProvider(logs)));
            var client = factory.CreateClient();
            var reloads = 0;
            using var reloadCount = ChangeToken.OnChange(
                factory.Services.GetRequiredService<IConfiguration>().GetReloadToken, () => Interlocked.Increment(ref reloads));
            var character = await NewCharacterAsync(client);
            Assert.Equal(HttpStatusCode.OK, (await ReadAsServerAsync(client, character.Id, ServerKey)).StatusCode);
            Assert.Empty(KeyErrors());

            await File.WriteAllTextAsync(file, KeyFile("short-one"));
            Assert.Equal(HttpStatusCode.Unauthorized, await WaitForReadStatusAsync(client, character.Id, HttpStatusCode.Unauthorized));
            // One save can raise two reloads, and each may log once. Let them settle, then let one request log for the last one.
            await WaitForReloadsToSettleAsync(() => Volatile.Read(ref reloads));
            Assert.Equal(HttpStatusCode.Unauthorized, (await ReadAsServerAsync(client, character.Id, ServerKey)).StatusCode);
            var afterFirstBreak = KeyErrors().Length;
            var reloadsBefore = Volatile.Read(ref reloads);
            for (var i = 0; i < 5; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await ReadAsServerAsync(client, character.Id, ServerKey)).StatusCode);
            }
            var afterMoreRequests = KeyErrors().Length;
            Assert.True(reloadsBefore == Volatile.Read(ref reloads), "Setup error: the settings reloaded during the extra requests.");

            await File.WriteAllTextAsync(file, KeyFile(SecondServerKey));
            Assert.Equal(HttpStatusCode.OK, await WaitForReadStatusAsync(client, character.Id, HttpStatusCode.OK));
            await File.WriteAllTextAsync(file, KeyFile("short-two"));
            Assert.Equal(HttpStatusCode.Unauthorized, await WaitForReadStatusAsync(client, character.Id, HttpStatusCode.Unauthorized));
            var afterSecondBreak = KeyErrors().Length;

            Assert.True(afterFirstBreak >= 1, $"Expected the bad config to be logged, got {afterFirstBreak} errors.");
            Assert.Equal(afterFirstBreak, afterMoreRequests);
            Assert.True(afterSecondBreak > afterMoreRequests, $"Expected a new error after the second break, got {afterSecondBreak} after {afterMoreRequests}.");
            Assert.All(KeyErrors(), m => Assert.Contains(GameServerOptions.Section, m));
            Assert.DoesNotContain(logs.Messages, m => m.Contains("short-one") || m.Contains("short-two") || m.Contains(ServerKey) || m.Contains(SecondServerKey));
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        string[] KeyErrors() => logs.Entries
            .Where(e => e.Category == typeof(GameServerAuthenticationHandler).FullName && e.Level == LogLevel.Error)
            .Select(e => e.Message)
            .ToArray();

        static string KeyFile(string key) => JsonSerializer.Serialize(new { GameServers = new { Keys = new Dictionary<string, string> { ["1"] = key } } });
    }

    // Returns once no settings reload has happened for 1 s, or after 15 s.
    private static async Task WaitForReloadsToSettleAsync(Func<int> reloads)
    {
        var last = reloads();
        var quietSince = DateTime.UtcNow;
        for (var deadline = DateTime.UtcNow.AddSeconds(15); DateTime.UtcNow < deadline && DateTime.UtcNow - quietSince < TimeSpan.FromSeconds(1); await Task.Delay(100))
        {
            if (reloads() != last)
            {
                last = reloads();
                quietSince = DateTime.UtcNow;
            }
        }
    }

    // File reloads arrive on a watcher thread, so this polls the server read until it answers the expected status or 15 s pass.
    private static async Task<HttpStatusCode> WaitForReadStatusAsync(HttpClient client, Guid id, HttpStatusCode expected)
    {
        var last = HttpStatusCode.OK;
        for (var deadline = DateTime.UtcNow.AddSeconds(15); DateTime.UtcNow < deadline; await Task.Delay(100))
        {
            last = (await ReadAsServerAsync(client, id, ServerKey)).StatusCode;
            if (last == expected)
            {
                break;
            }
        }
        return last;
    }

    [Fact]
    public async Task A_request_with_a_valid_session_and_a_valid_server_key_counts_as_a_game_server()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (_, character) = await NewOwnedCharacterAsync(client);
        var other = await LoginAsync(client);

        var read = new HttpRequestMessage(HttpMethod.Get, $"/characters/{character.Id}");
        read.Headers.Authorization = new AuthenticationHeaderValue("Bearer", other);
        read.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);
        var readResponse = await client.SendAsync(read);

        var write = new HttpRequestMessage(HttpMethod.Put, $"/characters/{character.Id}/progress")
        {
            Content = JsonContent.Create(new { level = 4, xp = 40L, currency = 4L, version = character.Version }),
        };
        write.Headers.Authorization = new AuthenticationHeaderValue("Bearer", other);
        write.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);
        var writeResponse = await client.SendAsync(write);

        Assert.Equal(HttpStatusCode.OK, readResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, writeResponse.StatusCode);
        Assert.Equal(4, (await StoredAsync(factory, character.Id)).Level);
    }

    [Fact]
    public async Task The_contract_shows_integer_fields_as_plain_integers()
    {
        await using var factory = new BackendFactory();
        var json = await factory.CreateClient().GetStringAsync("/openapi/v1.json");
        using var document = JsonDocument.Parse(json);
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        foreach (var schema in new[] { "CharacterResponse", "ProgressRequest" })
        {
            foreach (var field in new[] { "level", "xp", "currency", "version" })
            {
                var property = schemas.GetProperty(schema).GetProperty("properties").GetProperty(field);
                Assert.True(property.GetProperty("type").ValueKind == JsonValueKind.String && property.GetProperty("type").GetString() == "integer",
                    $"{schema}.{field} is {property.GetProperty("type")}");
                Assert.False(property.TryGetProperty("pattern", out _), $"{schema}.{field} has a pattern");
            }
        }
    }

    [Fact]
    public async Task A_server_key_is_not_accepted_as_a_session_token()
    {
        // A key in session-token form too, so the session handler hashes and looks it up instead of rejecting its shape.
        var tokenShapedKey = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await using var factory = await StartAsync(new Dictionary<string, string?> { ["GameServers:Keys:2"] = tokenShapedKey });
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);

        foreach (var key in new[] { ServerKey, tokenShapedKey })
        {
            Assert.Equal(HttpStatusCode.OK, (await ReadAsServerAsync(client, character.Id, key)).StatusCode);
            foreach (var (method, path) in new[]
            {
                ("GET", "/accounts/me"), ("GET", "/characters"), ($"GET", $"/characters/{character.Id}"),
                ("PUT", $"/characters/{character.Id}/progress"), ("POST", "/auth/logout"),
            })
            {
                var request = new HttpRequestMessage(new HttpMethod(method), path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                if (method == "PUT")
                {
                    request.Content = JsonContent.Create(new { level = 2, xp = 0L, currency = 0L, version = character.Version });
                }
                Assert.True((await client.SendAsync(request)).StatusCode == HttpStatusCode.Unauthorized, $"{method} {path} with the key as a Bearer token");
            }
        }
        await AssertUnchangedAsync(factory, character);
    }

    [Fact]
    public async Task A_server_key_does_not_work_on_player_only_endpoints()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (_, character) = await NewOwnedCharacterAsync(client);
        var account = (await StoredAccountIdAsync(factory, character.Id)).ToString();

        foreach (var (method, path, body) in new (string, string, object?)[]
        {
            ("GET", "/accounts/me", null),
            ("GET", "/accounts", null),
            ("PUT", $"/accounts/{account}/role", new { role = "Admin" }),
            ("GET", "/characters", null),
            ("POST", "/characters", new { name = NewName(), @class = "Warrior" }),
            ("DELETE", $"/characters/{character.Id}", null),
            ("POST", "/auth/logout", null),
        })
        {
            var request = new HttpRequestMessage(new HttpMethod(method), path);
            request.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }
            Assert.True((await client.SendAsync(request)).StatusCode == HttpStatusCode.Unauthorized, $"{method} {path} with a server key");
        }
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        Assert.True(await db.Characters.AnyAsync(c => c.Id == character.Id));
        Assert.Equal(AccountRole.Player, await db.Accounts.Where(a => a.Id == Guid.Parse(account)).Select(a => a.Role).SingleAsync());
    }

    [Fact]
    public async Task A_game_server_reads_any_character_and_players_still_only_their_own()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (owner, character) = await NewOwnedCharacterAsync(client);
        var other = await LoginAsync(client);

        var asServer = await ReadAsServerAsync(client, character.Id, ServerKey);
        Assert.Equal(HttpStatusCode.OK, asServer.StatusCode);
        Assert.Equal(character, await asServer.Content.ReadFromJsonAsync<CharacterResponse>());
        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsServerAsync(client, Guid.NewGuid(), ServerKey)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadAsServerAsync(client, character.Id, "wrong")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await ReadAsPlayerAsync(client, character.Id, owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsPlayerAsync(client, character.Id, other)).StatusCode);
        // A wrong server key next to a player's session doesn't widen what the player can read.
        var mixed = new HttpRequestMessage(HttpMethod.Get, $"/characters/{character.Id}");
        mixed.Headers.Authorization = new AuthenticationHeaderValue("Bearer", other);
        mixed.Headers.Add(GameServerAuthenticationHandler.HeaderName, "wrong");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(mixed)).StatusCode);
    }

    [Fact]
    public async Task Reads_return_the_version_and_a_write_with_the_new_version_succeeds()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);

        var first = await WriteProgressAsync(client, character.Id, new { level = 2, xp = 5L, currency = 0L, version = character.Version }, ServerKey);
        var read = (await (await ReadAsServerAsync(client, character.Id, ServerKey)).Content.ReadFromJsonAsync<CharacterResponse>())!;
        var second = await WriteProgressAsync(client, character.Id, new { level = 2, xp = 9L, currency = 0L, version = read.Version }, ServerKey);

        Assert.Equal((await first.Content.ReadFromJsonAsync<CharacterResponse>())!.Version, read.Version);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(9, (await StoredAsync(factory, character.Id)).Xp);
    }

    [Fact]
    public async Task A_write_with_unchanged_values_still_takes_a_new_version()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);

        var response = await WriteProgressAsync(client, character.Id, new { level = 1, xp = 0L, currency = 0L, version = character.Version }, ServerKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var written = (await response.Content.ReadFromJsonAsync<CharacterResponse>())!;
        Assert.NotEqual(character.Version, written.Version);
        Assert.Equal(written.Version, (await StoredAsync(factory, character.Id)).Version);
    }

    [Fact]
    public async Task A_stale_version_returns_a_409_problem_and_changes_nothing()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);
        var town = await WriteProgressAsync(client, character.Id, new { level = 3, xp = 30L, currency = 3L, version = character.Version }, ServerKey);
        var afterTown = (await town.Content.ReadFromJsonAsync<CharacterResponse>())!;

        // The dungeon still holds the version from before the town's write.
        var dungeon = await WriteProgressAsync(client, character.Id, new { level = 9, xp = 90L, currency = 9L, version = character.Version }, ServerKey);

        Assert.Equal(HttpStatusCode.Conflict, dungeon.StatusCode);
        Assert.Equal("application/problem+json", dungeon.Content.Headers.ContentType?.MediaType);
        await AssertUnchangedAsync(factory, afterTown);
    }

    [Fact]
    public async Task Parallel_writes_with_the_same_version_give_one_200_and_409s()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        for (var round = 0; round < 10; round++)
        {
            var character = await NewCharacterAsync(client);

            var responses = await Task.WhenAll(Enumerable.Range(1, 8).Select(level =>
                WriteProgressAsync(client, character.Id, new { level, xp = 0L, currency = 0L, version = character.Version }, ServerKey)));

            var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.All(responses.Where(r => r != winner), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
            Assert.Equal((await winner.Content.ReadFromJsonAsync<CharacterResponse>())!.Level, (await StoredAsync(factory, character.Id)).Level);
        }
    }

    [Fact]
    public async Task A_progress_write_for_an_unknown_character_returns_404()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();

        var response = await WriteProgressAsync(client, Guid.NewGuid(), new { level = 2, xp = 0L, currency = 0L, version = 1u }, ServerKey);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("{\"level\":0,\"xp\":0,\"currency\":0,\"version\":V}", "level")]
    [InlineData("{\"level\":21,\"xp\":0,\"currency\":0,\"version\":V}", "level")]
    [InlineData("{\"level\":-1,\"xp\":0,\"currency\":0,\"version\":V}", "level")]
    [InlineData("{\"level\":1,\"xp\":-1,\"currency\":0,\"version\":V}", "xp")]
    [InlineData("{\"level\":1,\"xp\":0,\"currency\":-1,\"version\":V}", "currency")]
    [InlineData("{\"xp\":0,\"currency\":0,\"version\":V}", "body")]
    [InlineData("{\"level\":1,\"currency\":0,\"version\":V}", "body")]
    [InlineData("{\"level\":1,\"xp\":0,\"version\":V}", "body")]
    [InlineData("{\"level\":1,\"xp\":0,\"currency\":0}", "body")]
    [InlineData("{\"level\":null,\"xp\":0,\"currency\":0,\"version\":V}", "body")]
    [InlineData("{\"level\":\"5\",\"xp\":0,\"currency\":0,\"version\":V}", "body")]
    [InlineData("{\"level\":1,\"xp\":\"0\",\"currency\":0,\"version\":V}", "body")]
    [InlineData("{\"level\":1.5,\"xp\":0,\"currency\":0,\"version\":V}", "body")]
    [InlineData("{\"level\":3000000000,\"xp\":0,\"currency\":0,\"version\":V}", "body")]
    [InlineData("{\"level\":1,\"xp\":0,\"currency\":0,\"version\":-1}", "body")]
    [InlineData("{\"level\":1,\"xp\":0,\"currency\":0,\"version\":\"V\"}", "body")]
    [InlineData("[1,0,0]", "body")]
    [InlineData("{not json", "body")]
    [InlineData("", "body")]
    public async Task Invalid_progress_returns_a_400_problem_and_changes_nothing(string body, string errorKey)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);
        var request = new HttpRequestMessage(HttpMethod.Put, $"/characters/{character.Id}/progress")
        {
            Content = new StringContent(body.Replace("V", character.Version.ToString()), null, "application/json"),
        };
        request.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(errorKey, out _), $"expected a '{errorKey}' error");
        await AssertUnchangedAsync(factory, character);
    }

    [Fact]
    public async Task A_non_json_progress_body_returns_a_400_problem()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);
        var request = new HttpRequestMessage(HttpMethod.Put, $"/characters/{character.Id}/progress")
        {
            Content = new StringContent("level=2", null, "text/plain"),
        };
        request.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(20, long.MaxValue, long.MaxValue)]
    public async Task Progress_at_the_edges_of_the_invariants_is_accepted(int level, long xp, long currency)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await NewCharacterAsync(client);

        var response = await WriteProgressAsync(client, character.Id, new { level, xp, currency, version = character.Version }, ServerKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await StoredAsync(factory, character.Id);
        Assert.Equal((level, xp, currency), (stored.Level, stored.Xp, stored.Currency));
    }

    [Fact]
    public async Task A_short_server_key_stops_the_app_at_startup()
    {
        await using var factory = new BackendFactory(postgres.ConnectionString, new Dictionary<string, string?> { ["GameServers:Keys:0"] = "short" });
        StartupAssert.Fails(factory);
    }

    [Fact]
    public async Task The_key_length_validation_rejects_short_keys_ignores_blank_ones_and_names_the_setting()
    {
        await using var factory = new BackendFactory();
        var validators = factory.Services.GetServices<IValidateOptions<GameServerOptions>>().ToArray();
        Microsoft.Extensions.Options.ValidateOptionsResult[] Validate(params string?[] keys) =>
            validators.Select(v => v.Validate(Options.DefaultName, new GameServerOptions { Keys = keys })).ToArray();

        var failure = Assert.Single(Validate(ServerKey, new string('k', GameServerOptions.MinKeyLength - 1)), r => r.Failed);
        Assert.Contains("GameServers:Keys", failure.FailureMessage);
        Assert.All(Validate(new string('k', GameServerOptions.MinKeyLength), "", "  ", null), r => Assert.False(r.Failed));
        Assert.All(Validate(), r => Assert.False(r.Failed));
    }

    [Fact]
    public void Key_comparison_needs_an_exact_match_with_one_of_the_keys()
    {
        string[] keys = [ServerKey, SecondServerKey];

        Assert.True(GameServerAuthenticationHandler.IsKnownKey(ServerKey, keys));
        Assert.True(GameServerAuthenticationHandler.IsKnownKey(SecondServerKey, keys));
        Assert.False(GameServerAuthenticationHandler.IsKnownKey(ServerKey.ToUpperInvariant(), keys));
        Assert.False(GameServerAuthenticationHandler.IsKnownKey(ServerKey + " ", keys));
        Assert.False(GameServerAuthenticationHandler.IsKnownKey(ServerKey[..10], keys));
        Assert.False(GameServerAuthenticationHandler.IsKnownKey(ServerKey, []));
    }

    [Fact]
    public async Task The_contract_marks_which_kind_of_caller_each_character_endpoint_accepts()
    {
        await using var factory = new BackendFactory();
        using var document = JsonDocument.Parse(await factory.CreateClient().GetStringAsync("/openapi/v1.json"));
        var root = document.RootElement;

        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty(GameServerAuthenticationHandler.SchemeName);
        Assert.Equal("apiKey", scheme.GetProperty("type").GetString());
        Assert.Equal("header", scheme.GetProperty("in").GetString());
        Assert.Equal(GameServerAuthenticationHandler.HeaderName, scheme.GetProperty("name").GetString());

        Assert.Equal([GameServerAuthenticationHandler.SchemeName], Schemes(root, "/characters/{id}/progress", "put"));
        Assert.Equal([GameServerAuthenticationHandler.SchemeName], Schemes(root, "/characters/{id}/skills", "put"));
        Assert.Equal([SessionAuthenticationHandler.SchemeName, GameServerAuthenticationHandler.SchemeName], Schemes(root, "/characters/{id}/skills", "get"));
        Assert.Equal([GameServerAuthenticationHandler.SchemeName], Schemes(root, "/characters/{id}/items", "put"));
        Assert.Equal([SessionAuthenticationHandler.SchemeName, GameServerAuthenticationHandler.SchemeName], Schemes(root, "/characters/{id}/items", "get"));
        Assert.Equal([GameServerAuthenticationHandler.SchemeName], Schemes(root, "/items/next-id", "get"));
        Assert.Equal([GameServerAuthenticationHandler.SchemeName], Schemes(root, "/auth/session-check", "post"));
        Assert.Equal([SessionAuthenticationHandler.SchemeName, GameServerAuthenticationHandler.SchemeName], Schemes(root, "/characters/{id}", "get"));
        Assert.Equal([SessionAuthenticationHandler.SchemeName], Schemes(root, "/characters/{id}", "delete"));
        Assert.Equal([SessionAuthenticationHandler.SchemeName], Schemes(root, "/characters", "get"));
        Assert.Equal([SessionAuthenticationHandler.SchemeName], Schemes(root, "/characters", "post"));
        Assert.Equal([SessionAuthenticationHandler.SchemeName], Schemes(root, "/accounts/me", "get"));
        Assert.Equal([SessionAuthenticationHandler.SchemeName], Schemes(root, "/accounts/{id}/role", "put"));
        Assert.Empty(Schemes(root, "/health", "get"));
        Assert.Empty(Schemes(root, "/auth/dev-login", "post"));
    }

    // Client writes allowed by CLAUDE.md "Rules" and docs/plan/M7-backend.md "Client writes", plus the bans of docs/plan/M8-backend.md. Every other write must be server-only.
    private static readonly HashSet<(string Method, string Path)> ClientWriteAllowlist =
    [
        ("POST", "/auth/dev-login"),
        ("POST", "/auth/logout"),
        ("PUT", "/accounts/{id}/role"),
        ("PUT", "/accounts/bans/{characterName}"),
        ("DELETE", "/accounts/bans/{characterName}"),
        ("POST", "/characters"),
        ("DELETE", "/characters/{id}"),
    ];

    private static readonly string[] WriteMethods = ["POST", "PUT", "PATCH", "DELETE"];

    [Fact]
    public async Task Every_write_endpoint_in_the_contract_is_server_only_except_the_client_write_allowlist()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var contractWrites = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject()
                .Select(operation => (Method: operation.Name.ToUpperInvariant(), Path: path.Name)))
            .Where(w => WriteMethods.Contains(w.Method))
            .ToHashSet();

        // Every write the app routes is in the contract, so none escapes this check by being left out of it.
        var routedWrites = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? WriteMethods)
                .Select(method => (Method: method, Path: ContractPath(e.RoutePattern.RawText))))
            .Where(w => WriteMethods.Contains(w.Method))
            .ToHashSet();
        Assert.Empty(routedWrites.Except(contractWrites));
        Assert.Empty(ClientWriteAllowlist.Except(contractWrites));

        var serverOnly = contractWrites.Except(ClientWriteAllowlist).ToArray();
        Assert.NotEmpty(serverOnly);
        foreach (var (method, path) in serverOnly)
        {
            var where = $"{method} {path}";
            Assert.True(Schemes(document.RootElement, path, method.ToLowerInvariant()).SequenceEqual([GameServerAuthenticationHandler.SchemeName]),
                $"{where} isn't marked server-only in the contract");

            var url = System.Text.RegularExpressions.Regex.Replace(path, "\\{[^}]+\\}", Guid.NewGuid().ToString());
            var anonymous = await client.SendAsync(Request(method, url));
            Assert.True(anonymous.StatusCode == HttpStatusCode.Unauthorized, $"{where} without auth gave {(int)anonymous.StatusCode}");

            var player = Request(method, url);
            player.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var asPlayer = await client.SendAsync(player);
            Assert.True(asPlayer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
                $"{where} with a player session gave {(int)asPlayer.StatusCode}");

            var server = Request(method, url);
            server.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);
            var asServer = await client.SendAsync(server);
            Assert.False(asServer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
                $"{where} with a server key gave {(int)asServer.StatusCode}");
        }
    }

    private static HttpRequestMessage Request(string method, string url) =>
        new(new HttpMethod(method), url) { Content = new StringContent("{}", null, "application/json") };

    // "/characters/{id:guid}/" in routing is "/characters/{id}" in the contract.
    private static string ContractPath(string? routePattern)
    {
        var path = System.Text.RegularExpressions.Regex.Replace(routePattern ?? "", "\\{([^}:?]+)[^}]*\\}", "{$1}").TrimEnd('/');
        return path.StartsWith('/') ? path : "/" + path;
    }

    private static string[] Schemes(JsonElement root, string path, string method) =>
        root.GetProperty("paths").GetProperty(path).GetProperty(method).TryGetProperty("security", out var security)
            ? security.EnumerateArray().SelectMany(s => s.EnumerateObject().Select(p => p.Name)).ToArray()
            : [];

    private static string NewKey() => "test-server-key-" + Guid.NewGuid().ToString("N");

    // 12 characters, the longest valid character name; also a valid account name.
    private static string NewName() => "n" + Guid.NewGuid().ToString("N")[..11];

    private async Task<BackendFactory> StartAsync(IReadOnlyDictionary<string, string?>? extra = null, bool withKeys = true)
    {
        var settings = new Dictionary<string, string?> { ["Auth:DevLogin:Enabled"] = "true" };
        if (withKeys)
        {
            settings["GameServers:Keys:0"] = ServerKey;
            settings["GameServers:Keys:1"] = SecondServerKey;
        }
        foreach (var (key, value) in extra ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }
        var factory = new BackendFactory(postgres.ConnectionString, settings);
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Database.MigrateAsync();
        return factory;
    }

    private static async Task<string> LoginAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/auth/dev-login", new DevLoginRequest(NewName()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
    }

    private static async Task<(string Token, CharacterResponse Character)> NewOwnedCharacterAsync(HttpClient client)
    {
        var token = await LoginAsync(client);
        var request = new HttpRequestMessage(HttpMethod.Post, "/characters")
        {
            Content = JsonContent.Create(new CreateCharacterRequest(NewName(), CharacterClass.Warrior)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (token, (await response.Content.ReadFromJsonAsync<CharacterResponse>())!);
    }

    private static async Task<CharacterResponse> NewCharacterAsync(HttpClient client) => (await NewOwnedCharacterAsync(client)).Character;

    private static Task<HttpResponseMessage> WriteProgressAsync(HttpClient client, Guid id, object body, string? serverKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/characters/{id}/progress") { Content = JsonContent.Create(body) };
        if (serverKey is not null)
        {
            request.Headers.Add(GameServerAuthenticationHandler.HeaderName, serverKey);
        }
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> ReadAsServerAsync(HttpClient client, Guid id, string serverKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/characters/{id}");
        request.Headers.Add(GameServerAuthenticationHandler.HeaderName, serverKey);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> ReadAsPlayerAsync(HttpClient client, Guid id, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/characters/{id}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private static async Task<Character> StoredAsync(BackendFactory factory, Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Characters.AsNoTracking().SingleAsync(c => c.Id == id);
    }

    private static async Task<Guid> StoredAccountIdAsync(BackendFactory factory, Guid characterId) => (await StoredAsync(factory, characterId)).AccountId;

    private static async Task AssertUnchangedAsync(BackendFactory factory, CharacterResponse expected)
    {
        var stored = await StoredAsync(factory, expected.Id);
        Assert.Equal((expected.Level, expected.Xp, expected.Currency, expected.Version), (stored.Level, stored.Xp, stored.Currency, stored.Version));
    }
}
