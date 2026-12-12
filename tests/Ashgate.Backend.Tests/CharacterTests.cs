using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Characters;
using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Ashgate.Backend.Tests;

// The test class shares one database, so every test uses fresh random account and character names.
public sealed class CharacterTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly Dictionary<string, string?> DevLoginOn = new() { ["Auth:DevLogin:Enabled"] = "true" };

    [Theory]
    [InlineData("GET", "/characters")]
    [InlineData("POST", "/characters")]
    [InlineData("GET", "/characters/7c9e6679-7425-40de-944b-e07fc1f90ae7")]
    [InlineData("DELETE", "/characters/7c9e6679-7425-40de-944b-e07fc1f90ae7")]
    public async Task Character_endpoints_return_401_without_a_session(string method, string path)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);

        var anonymous = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
        {
            anonymous.Content = JsonContent.Create(new CreateCharacterRequest(NewName(), CharacterClass.Warrior));
        }
        var response = await client.SendAsync(anonymous);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);

        await LogoutAsync(client, token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, method, path, token, NewName())).StatusCode);
    }

    [Fact]
    public async Task Character_endpoints_work_with_a_session()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);
        var name = NewName();

        var created = await SendAsync(client, "POST", "/characters", token, name);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var character = (await created.Content.ReadFromJsonAsync<CharacterResponse>())!;
        Assert.Equal($"/characters/{character.Id}", created.Headers.Location?.OriginalString);

        var get = await SendAsync(client, "GET", $"/characters/{character.Id}", token);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(character, await get.Content.ReadFromJsonAsync<CharacterResponse>());

        var list = await SendAsync(client, "GET", "/characters", token);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal([character], (await list.Content.ReadFromJsonAsync<CharacterResponse[]>())!);

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, "DELETE", $"/characters/{character.Id}", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, "GET", $"/characters/{character.Id}", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, "DELETE", $"/characters/{character.Id}", token)).StatusCode);
    }

    [Fact]
    public async Task A_new_character_starts_at_level_1_with_no_progress()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);
        var name = NewName();

        var character = await CreateAsync(client, token, name);

        Assert.Equal(name, character.Name);
        Assert.Equal(CharacterClass.Warrior, character.Class);
        Assert.Null(character.AdvancedClass);
        Assert.Equal(1, character.Level);
        Assert.Equal(0, character.Xp);
        Assert.Equal(0, character.Currency);
        Assert.Contains("\"class\":\"Warrior\"", await (await SendAsync(client, "GET", $"/characters/{character.Id}", token)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task One_account_creates_and_lists_up_to_4_characters_by_default_and_the_5th_is_rejected()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);
        var created = new List<CharacterResponse>();
        for (var i = 0; i < 4; i++)
        {
            created.Add(await CreateAsync(client, token, NewName()));
        }

        var fifth = await SendAsync(client, "POST", "/characters", token, NewName());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, fifth.StatusCode);
        Assert.Equal("application/problem+json", fifth.Content.Headers.ContentType?.MediaType);
        var listed = await (await SendAsync(client, "GET", "/characters", token)).Content.ReadFromJsonAsync<CharacterResponse[]>();
        Assert.Equal(created.Select(c => c.Id).Order(), listed!.Select(c => c.Id).Order());
    }

    [Fact]
    public async Task The_character_limit_comes_from_configuration_and_deleting_frees_a_slot()
    {
        await using var factory = await StartAsync(new Dictionary<string, string?> { ["Characters:MaxPerAccount"] = "2" });
        var client = factory.CreateClient();
        var token = await LoginAsync(client);
        var first = await CreateAsync(client, token, NewName());
        await CreateAsync(client, token, NewName());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(client, "POST", "/characters", token, NewName())).StatusCode);

        await SendAsync(client, "DELETE", $"/characters/{first.Id}", token);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(client, "POST", "/characters", token, NewName())).StatusCode);
    }

    [Fact]
    public async Task A_non_positive_character_limit_stops_the_app_at_startup()
    {
        await using var factory = new BackendFactory(postgres.ConnectionString, new Dictionary<string, string?> { ["Characters:MaxPerAccount"] = "0" });
        // Only "it throws": a failed start can surface as OptionsValidationException or, depending on timing, ObjectDisposedException.
        Assert.ThrowsAny<Exception>(() => factory.Services);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task The_character_limit_validation_rejects_non_positive_values_and_names_the_setting(int limit)
    {
        await using var factory = new BackendFactory();
        var validators = factory.Services.GetServices<IValidateOptions<CharacterOptions>>().ToArray();

        var results = validators.Select(v => v.Validate(Options.DefaultName, new CharacterOptions { MaxPerAccount = limit })).ToArray();

        var failure = Assert.Single(results, r => r.Failed);
        Assert.Contains("Characters:MaxPerAccount", failure.FailureMessage);
        Assert.All(validators, v => Assert.False(v.Validate(Options.DefaultName, new CharacterOptions { MaxPerAccount = 1 }).Failed));
    }

    [Fact]
    public async Task A_name_taken_by_any_character_returns_409_ignoring_case()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var owner = await LoginAsync(client);
        var other = await LoginAsync(client);
        var name = NewName();
        await CreateAsync(client, owner, name);

        var sameAccount = await SendAsync(client, "POST", "/characters", owner, name);
        Assert.Equal(HttpStatusCode.Conflict, sameAccount.StatusCode);
        Assert.Equal("application/problem+json", sameAccount.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, "POST", "/characters", other, name)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, "POST", "/characters", other, name.ToUpperInvariant())).StatusCode);
        Assert.Empty((await (await SendAsync(client, "GET", "/characters", other)).Content.ReadFromJsonAsync<CharacterResponse[]>())!);
    }

    [Fact]
    public async Task A_deleted_characters_name_is_free_again_for_any_account()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var owner = await LoginAsync(client);
        var other = await LoginAsync(client);
        var name = NewName();
        var character = await CreateAsync(client, owner, name);

        await SendAsync(client, "DELETE", $"/characters/{character.Id}", owner);

        var reused = await CreateAsync(client, other, name.ToUpperInvariant());
        Assert.NotEqual(character.Id, reused.Id);
    }

    [Fact]
    public async Task Parallel_creates_of_one_name_give_one_201_and_409s()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var tokens = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            tokens.Add(await LoginAsync(client));
        }
        var name = NewName();

        var responses = await Task.WhenAll(tokens.Select(t => SendAsync(client, "POST", "/characters", t, name)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
    }

    [Fact]
    public async Task Parallel_creates_on_one_account_never_pass_the_limit()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => SendAsync(client, "POST", "/characters", token, NewName())));

        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(6, responses.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
        var listed = await (await SendAsync(client, "GET", "/characters", token)).Content.ReadFromJsonAsync<CharacterResponse[]>();
        Assert.Equal(4, listed!.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("abcdefghijklm")]
    [InlineData("has space")]
    [InlineData("dash-name")]
    [InlineData("héllo")]
    [InlineData("名前名前")]
    public async Task Names_that_break_the_rules_return_400(string? name)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);

        var response = await SendAsync(client, "POST", "/characters", token, name);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"name\"", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("abcdefghijkl")]
    [InlineData("Under_Sc_09")]
    public async Task Names_at_the_edges_of_the_rules_are_accepted(string name)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);

        var character = await CreateAsync(client, token, name);

        Assert.Equal(name, character.Name);
    }

    [Theory]
    [InlineData("{\"name\":\"NAME\"}")]
    [InlineData("{\"name\":\"NAME\",\"class\":null}")]
    [InlineData("{\"name\":\"NAME\",\"class\":7}")]
    [InlineData("{\"name\":\"NAME\",\"class\":0}")]
    [InlineData("{\"name\":\"NAME\",\"class\":\"0\"}")]
    [InlineData("{\"name\":\"NAME\",\"class\":\"warrior\"}")]
    [InlineData("{\"name\":\"NAME\",\"class\":\"WARRIOR\"}")]
    [InlineData("{\"name\":\"NAME\",\"class\":\" Warrior\"}")]
    [InlineData("{\"name\":\"NAME\",\"class\":\"Mage\"}")]
    [InlineData("{not json")]
    [InlineData("")]
    public async Task A_missing_or_unknown_class_or_a_bad_body_returns_400(string body)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);
        var request = new HttpRequestMessage(HttpMethod.Post, "/characters")
        {
            Content = new StringContent(body.Replace("NAME", NewName()), null, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_wrong_class_case_or_a_non_json_body_returns_a_400_problem_listing_the_classes()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);

        var wrongCase = new HttpRequestMessage(HttpMethod.Post, "/characters")
        {
            Content = new StringContent($"{{\"name\":\"{NewName()}\",\"class\":\"warrior\"}}", null, "application/json"),
        };
        wrongCase.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var wrongCaseResponse = await client.SendAsync(wrongCase);
        Assert.Equal(HttpStatusCode.BadRequest, wrongCaseResponse.StatusCode);
        Assert.Contains("Warrior", await wrongCaseResponse.Content.ReadAsStringAsync());

        var text = new HttpRequestMessage(HttpMethod.Post, "/characters") { Content = new StringContent("name=abc", null, "text/plain") };
        text.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var textResponse = await client.SendAsync(text);
        Assert.Equal(HttpStatusCode.BadRequest, textResponse.StatusCode);
        Assert.Equal("application/problem+json", textResponse.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Another_accounts_character_returns_404_and_is_left_alone()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var owner = await LoginAsync(client);
        var other = await LoginAsync(client);
        var character = await CreateAsync(client, owner, NewName());

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, "GET", $"/characters/{character.Id}", other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, "DELETE", $"/characters/{character.Id}", other)).StatusCode);
        Assert.Empty((await (await SendAsync(client, "GET", "/characters", other)).Content.ReadFromJsonAsync<CharacterResponse[]>())!);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, "GET", $"/characters/{character.Id}", owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, "GET", $"/characters/{Guid.NewGuid()}", owner)).StatusCode);
    }

    [Fact]
    public async Task The_database_keeps_names_unique_ignoring_case()
    {
        await using var factory = await StartAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        var accountId = await NewAccountAsync(db);
        var name = NewName();
        db.Characters.Add(NewCharacter(accountId, name));
        await db.SaveChangesAsync();

        db.Characters.Add(NewCharacter(accountId, name.ToUpperInvariant()));
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        var postgresError = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgresError.SqlState);
        Assert.Equal("IX_Characters_NameKey", postgresError.ConstraintName);
    }

    [Theory]
    [InlineData(0, 0, 0, "CK_Characters_Level")]
    [InlineData(21, 0, 0, "CK_Characters_Level")]
    [InlineData(1, -1, 0, "CK_Characters_Xp")]
    [InlineData(1, 0, -1, "CK_Characters_Currency")]
    public async Task The_database_rejects_values_outside_the_invariants(int level, long xp, long currency, string constraint)
    {
        await using var factory = await StartAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        var accountId = await NewAccountAsync(db);
        var character = NewCharacter(accountId, NewName());
        character.Level = level;
        character.Xp = xp;
        character.Currency = currency;
        db.Characters.Add(character);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        var postgresError = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.CheckViolation, postgresError.SqlState);
        Assert.Equal(constraint, postgresError.ConstraintName);
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(20, long.MaxValue, long.MaxValue)]
    public async Task The_database_accepts_values_at_the_edges_of_the_invariants(int level, long xp, long currency)
    {
        await using var factory = await StartAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        var accountId = await NewAccountAsync(db);
        var character = NewCharacter(accountId, NewName());
        character.Level = level;
        character.Xp = xp;
        character.Currency = currency;
        db.Characters.Add(character);

        await db.SaveChangesAsync();
    }

    private static async Task<Guid> NewAccountAsync(AshgateDbContext db)
    {
        var name = NewName();
        var account = new Account { Name = name, NameKey = name, CreatedAt = DateTimeOffset.UtcNow };
        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        return account.Id;
    }

    private static Character NewCharacter(Guid accountId, string name) => new()
    {
        AccountId = accountId,
        Name = name,
        NameKey = CharacterNames.Key(name),
        Class = CharacterClass.Warrior,
        Level = 1,
        CreatedAt = DateTimeOffset.UtcNow,
    };

    // 12 characters, the longest valid character name; also a valid account name.
    private static string NewName() => "n" + Guid.NewGuid().ToString("N")[..11];

    private async Task<BackendFactory> StartAsync(IReadOnlyDictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>(DevLoginOn);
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

    private static async Task LogoutAsync(HttpClient client, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/auth/logout");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(request)).StatusCode);
    }

    private static async Task<CharacterResponse> CreateAsync(HttpClient client, string token, string name)
    {
        var response = await SendAsync(client, "POST", "/characters", token, name);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CharacterResponse>())!;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path, string token, string? name = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (method == "POST")
        {
            request.Content = JsonContent.Create(new CreateCharacterRequest(name!, CharacterClass.Warrior));
        }
        return client.SendAsync(request);
    }
}
