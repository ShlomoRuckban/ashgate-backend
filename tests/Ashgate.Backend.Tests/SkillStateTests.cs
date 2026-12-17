using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Characters;
using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ashgate.Backend.Tests;

// The test class shares one database, so every test uses fresh random account and character names.
public sealed class SkillStateTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly string ServerKey = "test-server-key-" + Guid.NewGuid().ToString("N");

    // A state in the game's shapes: the basic set, a ranked skill with milestone picks, a passive, a branch skill, gaps on the bar.
    private static object FullState(uint version, string? advancedClass = "BranchA") => new
    {
        advancedClass,
        skills = new object[]
        {
            new { skillId = "warrior.launcher", rank = 3, modifiers = new[] { "wide_arc" } },
            new { skillId = "warrior.shield_blast", rank = 1, modifiers = Array.Empty<string>() },
            new { skillId = "warrior.side_swing", rank = 1, modifiers = Array.Empty<string>() },
            new { skillId = "warrior.lunge", rank = 5, modifiers = new[] { "far_reach", "pull_in" } },
            new { skillId = "warrior.toughness", rank = 2, modifiers = Array.Empty<string>() },
            new { skillId = "warrior.shield_sweep", rank = 1, modifiers = Array.Empty<string>() },
        },
        skillbar = new object[]
        {
            new { slot = 1, skillId = "warrior.lunge" },
            new { slot = 3, skillId = "warrior.launcher" },
            new { slot = 9, skillId = "warrior.shield_sweep" },
        },
        version,
    };

    [Fact]
    public async Task A_server_writes_a_skill_state_and_the_server_and_the_owner_read_it_back()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (token, character) = await NewOwnedCharacterAsync(client);
        var leveled = await SetLevelAsync(client, character, 10);

        var response = await WriteSkillsAsync(client, character.Id, FullState(leveled.Version), ServerKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var written = (await response.Content.ReadFromJsonAsync<SkillStateResponse>())!;
        Assert.Equal(AdvancedBranch.BranchA, written.AdvancedClass);
        Assert.Equal(
            ["warrior.launcher", "warrior.lunge", "warrior.shield_blast", "warrior.shield_sweep", "warrior.side_swing", "warrior.toughness"],
            written.Skills.Select(s => s.SkillId));
        var lunge = written.Skills.Single(s => s.SkillId == "warrior.lunge");
        Assert.Equal(5, lunge.Rank);
        Assert.Equal(["far_reach", "pull_in"], lunge.Modifiers);
        Assert.Equal([new SkillbarSlot(1, "warrior.lunge"), new SkillbarSlot(3, "warrior.launcher"), new SkillbarSlot(9, "warrior.shield_sweep")], written.Skillbar);
        Assert.NotEqual(leveled.Version, written.Version);

        var asServer = await ReadSkillsAsync(client, character.Id, serverKey: ServerKey);
        var asOwner = await ReadSkillsAsync(client, character.Id, token: token);
        Assert.Equal(HttpStatusCode.OK, asServer.StatusCode);
        Assert.Equal(HttpStatusCode.OK, asOwner.StatusCode);
        Assert.Equal(Json(written), Json((await asServer.Content.ReadFromJsonAsync<SkillStateResponse>())!));
        Assert.Equal(Json(written), Json((await asOwner.Content.ReadFromJsonAsync<SkillStateResponse>())!));

        // The character read shows the same advanced class and version.
        var read = (await (await ReadCharacterAsync(client, character.Id, token)).Content.ReadFromJsonAsync<CharacterResponse>())!;
        Assert.Equal(("BranchA", written.Version), (read.AdvancedClass, read.Version));
    }

    [Fact]
    public async Task A_new_character_reads_as_no_skills_an_empty_bar_and_no_advanced_class()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (token, character) = await NewOwnedCharacterAsync(client);

        var state = (await (await ReadSkillsAsync(client, character.Id, token: token)).Content.ReadFromJsonAsync<SkillStateResponse>())!;

        Assert.Null(state.AdvancedClass);
        Assert.Empty(state.Skills);
        Assert.Empty(state.Skillbar);
        Assert.Equal(character.Version, state.Version);
    }

    [Fact]
    public async Task Another_accounts_player_gets_404_and_reading_needs_auth()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        var other = await LoginAsync(client);

        Assert.Equal(HttpStatusCode.NotFound, (await ReadSkillsAsync(client, character.Id, token: other)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadSkillsAsync(client, character.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReadSkillsAsync(client, Guid.NewGuid(), serverKey: ServerKey)).StatusCode);
    }

    [Fact]
    public async Task A_skill_write_without_auth_returns_401_and_with_a_player_session_403()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (token, character) = await NewOwnedCharacterAsync(client);
        var body = FullState(character.Version, advancedClass: null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await WriteSkillsAsync(client, character.Id, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WriteSkillsAsync(client, character.Id, body, serverKey: "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await WriteSkillsAsync(client, character.Id, body, token: token)).StatusCode);

        await AssertUnchangedAsync(factory, character.Id, character.Version);
    }

    [Fact]
    public async Task A_second_write_replaces_the_whole_state()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await SetLevelAsync(client, (await NewOwnedCharacterAsync(client)).Character, 12);
        var first = (await (await WriteSkillsAsync(client, character.Id, FullState(character.Version), ServerKey)).Content.ReadFromJsonAsync<SkillStateResponse>())!;

        var second = await WriteSkillsAsync(client, character.Id, new
        {
            advancedClass = (string?)null,
            skills = new[] { new { skillId = "warrior.hook", rank = 2, modifiers = new[] { "pull_in" } } },
            skillbar = new[] { new { slot = 2, skillId = "warrior.hook" } },
            version = first.Version,
        }, ServerKey);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var stored = await StoredStateAsync(factory, character.Id);
        Assert.Null(stored.Character.AdvancedClass);
        var skill = Assert.Single(stored.Skills);
        Assert.Equal(("warrior.hook", 2), (skill.SkillId, skill.Rank));
        Assert.Equal(["pull_in"], skill.Modifiers);
        Assert.Equal(new string?[] { null, "warrior.hook", null, null, null, null, null, null, null }, stored.Character.Skillbar);
    }

    [Theory]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"Warrior.Launcher","rank":1,"modifiers":[]}],"skillbar":[],"version":V}""", "skills[0].skillId")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"warrior..launcher","rank":1,"modifiers":[]}],"skillbar":[],"version":V}""", "skills[0].skillId")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"warrior.r2","rank":1,"modifiers":[]}],"skillbar":[],"version":V}""", "skills[0].skillId")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"","rank":1,"modifiers":[]}],"skillbar":[],"version":V}""", "skills[0].skillId")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":null,"rank":1,"modifiers":[]}],"skillbar":[],"version":V}""", "skills[0].skillId")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":1,"modifiers":[]},{"skillId":"a","rank":2,"modifiers":[]}],"skillbar":[],"version":V}""", "skills[1].skillId")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":0,"modifiers":[]}],"skillbar":[],"version":V}""", "skills[0].rank")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":11,"modifiers":[]}],"skillbar":[],"version":V}""", "skills[0].rank")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":1,"modifiers":["x","y"]}],"skillbar":[],"version":V}""", "skills[0].modifiers")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":1,"modifiers":["x"]}],"skillbar":[],"version":V}""", "skills[0].modifiers")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":3,"modifiers":["x","y","z"]}],"skillbar":[],"version":V}""", "skills[0].modifiers")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":3,"modifiers":["x","x"]}],"skillbar":[],"version":V}""", "skills[0].modifiers")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":3,"modifiers":["Bad"]}],"skillbar":[],"version":V}""", "skills[0].modifiers")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":3,"modifiers":["r2"]}],"skillbar":[],"version":V}""", "skills[0].modifiers")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":3,"modifiers":["mmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmm"]}],"skillbar":[],"version":V}""", "skills[0].modifiers")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":3,"modifiers":null}],"skillbar":[],"version":V}""", "skills[0].modifiers")]
    [InlineData("""{"advancedClass":null,"skills":[null],"skillbar":[],"version":V}""", "skills[0]")]
    [InlineData("""{"advancedClass":null,"skills":null,"skillbar":[],"version":V}""", "skills")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":1,"modifiers":[]}],"skillbar":[{"slot":0,"skillId":"a"}],"version":V}""", "skillbar[0].slot")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":1,"modifiers":[]}],"skillbar":[{"slot":10,"skillId":"a"}],"version":V}""", "skillbar[0].slot")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":1,"modifiers":[]},{"skillId":"b","rank":1,"modifiers":[]}],"skillbar":[{"slot":1,"skillId":"a"},{"slot":1,"skillId":"b"}],"version":V}""", "skillbar[1].slot")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":1,"modifiers":[]}],"skillbar":[{"slot":1,"skillId":"a"},{"slot":2,"skillId":"a"}],"version":V}""", "skillbar[1].skillId")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":1,"modifiers":[]}],"skillbar":[{"slot":1,"skillId":"b"}],"version":V}""", "skillbar[0].skillId")]
    [InlineData("""{"advancedClass":null,"skills":[],"skillbar":[null],"version":V}""", "skillbar[0]")]
    [InlineData("""{"advancedClass":null,"skills":[],"skillbar":null,"version":V}""", "skillbar")]
    [InlineData("""{"advancedClass":null,"skills":[],"skillbar":[{"slot":1,"skillId":"a"},{"slot":2,"skillId":"a"},{"slot":3,"skillId":"a"},{"slot":4,"skillId":"a"},{"slot":5,"skillId":"a"},{"slot":6,"skillId":"a"},{"slot":7,"skillId":"a"},{"slot":8,"skillId":"a"},{"slot":9,"skillId":"a"},{"slot":9,"skillId":"a"}],"version":V}""", "skillbar")]
    [InlineData("""{"advancedClass":"branchA","skills":[],"skillbar":[],"version":V}""", "body")]
    [InlineData("""{"advancedClass":"Holdfast","skills":[],"skillbar":[],"version":V}""", "body")]
    [InlineData("""{"advancedClass":0,"skills":[],"skillbar":[],"version":V}""", "body")]
    [InlineData("""{"skills":[],"skillbar":[],"version":V}""", "body")]
    [InlineData("""{"advancedClass":null,"skills":[],"skillbar":[]}""", "body")]
    [InlineData("""{"advancedClass":null,"skills":[{"skillId":"a","rank":"1","modifiers":[]}],"skillbar":[],"version":V}""", "body")]
    [InlineData("""[]""", "body")]
    public async Task An_invalid_skill_state_returns_a_400_problem_naming_the_field_and_changes_nothing(string body, string errorKey)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;

        var response = await WriteRawSkillsAsync(client, character.Id, body.Replace("V", character.Version.ToString()), "application/json");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(errorKey, out _), $"no '{errorKey}' error in {problem.RootElement}");
        await AssertUnchangedAsync(factory, character.Id, character.Version);
    }

    [Fact]
    public async Task Too_many_learned_skills_return_400()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        object State(int count) => new
        {
            advancedClass = (string?)null,
            skills = Enumerable.Range(0, count).Select(i => new { skillId = $"s{i}x", rank = 1, modifiers = Array.Empty<string>() }).ToArray(),
            skillbar = Array.Empty<object>(),
            version = character.Version,
        };

        var tooMany = await WriteSkillsAsync(client, character.Id, State(SkillLimits.MaxSkills + 1), ServerKey);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        await AssertUnchangedAsync(factory, character.Id, character.Version);

        Assert.Equal(HttpStatusCode.OK, (await WriteSkillsAsync(client, character.Id, State(SkillLimits.MaxSkills), ServerKey)).StatusCode);
        Assert.Equal(SkillLimits.MaxSkills, (await StoredStateAsync(factory, character.Id)).Skills.Count);
    }

    [Fact]
    public async Task Ids_at_the_edges_of_the_rules_are_accepted()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        var longId = "a." + new string('b', SkillLimits.IdMaxLength - 2);

        var ok = await WriteSkillsAsync(client, character.Id, new
        {
            advancedClass = (string?)null,
            skills = new[]
            {
                new { skillId = longId, rank = SkillLimits.MaxRank, modifiers = Enumerable.Range(0, SkillLimits.MaxRank - 1).Select(i => $"m{i}x").ToArray() },
                new { skillId = "r", rank = 2, modifiers = new[] { new string('m', SkillLimits.IdMaxLength) } },
            },
            skillbar = Array.Empty<object>(),
            version = character.Version,
        }, ServerKey);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var tooLong = await WriteSkillsAsync(client, character.Id, new
        {
            advancedClass = (string?)null,
            skills = new[] { new { skillId = longId + "b", rank = 1, modifiers = Array.Empty<string>() } },
            skillbar = Array.Empty<object>(),
            version = (await ReadVersionAsync(client, character.Id)),
        }, ServerKey);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        using var problem = JsonDocument.Parse(await tooLong.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("skills[0].skillId", out _), problem.RootElement.ToString());
        Assert.Equal(longId, Assert.Single((await StoredStateAsync(factory, character.Id)).Skills, s => s.SkillId.Length > 1).SkillId);
    }

    [Fact]
    public async Task A_non_json_skill_body_returns_a_400_problem()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;

        var response = await WriteRawSkillsAsync(client, character.Id, "advancedClass=BranchA", "text/plain");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchangedAsync(factory, character.Id, character.Version);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    public async Task An_advanced_class_below_level_10_returns_422_and_changes_nothing(int level)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await SetLevelAsync(client, (await NewOwnedCharacterAsync(client)).Character, level);

        var response = await WriteSkillsAsync(client, character.Id, FullState(character.Version, "BranchB"), ServerKey);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        await AssertUnchangedAsync(factory, character.Id, character.Version);

        // The same state without the advanced class is fine at that level.
        Assert.Equal(HttpStatusCode.OK, (await WriteSkillsAsync(client, character.Id, FullState(character.Version, null), ServerKey)).StatusCode);
    }

    [Theory]
    [InlineData(10, "BranchB")]
    [InlineData(20, "BranchA")]
    public async Task An_advanced_class_at_level_10_or_more_is_stored(int level, string branch)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await SetLevelAsync(client, (await NewOwnedCharacterAsync(client)).Character, level);

        var response = await WriteSkillsAsync(client, character.Id, FullState(character.Version, branch), ServerKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Enum.Parse<AdvancedBranch>(branch), (await StoredStateAsync(factory, character.Id)).Character.AdvancedClass);
    }

    [Fact]
    public async Task A_progress_write_below_level_10_with_an_advanced_class_stored_returns_422()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await SetLevelAsync(client, (await NewOwnedCharacterAsync(client)).Character, 10);
        var withBranch = (await (await WriteSkillsAsync(client, character.Id, FullState(character.Version), ServerKey)).Content.ReadFromJsonAsync<SkillStateResponse>())!;

        var down = await WriteProgressAsync(client, character.Id, new { level = 9, xp = 0L, currency = 0L, version = withBranch.Version });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, down.StatusCode);
        Assert.Equal("application/problem+json", down.Content.Headers.ContentType?.MediaType);
        await AssertUnchangedAsync(factory, character.Id, withBranch.Version);

        // Staying at 10 or more is fine, and so is going down once the server has cleared the branch.
        var stay = await WriteProgressAsync(client, character.Id, new { level = 10, xp = 5L, currency = 0L, version = withBranch.Version });
        Assert.Equal(HttpStatusCode.OK, stay.StatusCode);
        var cleared = await WriteSkillsAsync(client, character.Id, FullState((await stay.Content.ReadFromJsonAsync<CharacterResponse>())!.Version, null), ServerKey);
        var afterClear = (await cleared.Content.ReadFromJsonAsync<SkillStateResponse>())!;
        var downAgain = await WriteProgressAsync(client, character.Id, new { level = 9, xp = 0L, currency = 0L, version = afterClear.Version });
        Assert.Equal(HttpStatusCode.OK, downAgain.StatusCode);
        Assert.Equal(9, (await StoredStateAsync(factory, character.Id)).Character.Level);
    }

    [Fact]
    public async Task The_database_refuses_an_advanced_class_below_level_10_and_a_bar_without_9_slots()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();

        var branch = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlAsync($"UPDATE \"Characters\" SET \"AdvancedClass\" = 'BranchA' WHERE \"Id\" = {character.Id}"));
        Assert.Equal(("23514", "CK_Characters_AdvancedClass"), (branch.SqlState, branch.ConstraintName));

        var unknown = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlAsync($"UPDATE \"Characters\" SET \"Level\" = 10, \"AdvancedClass\" = 'Holdfast' WHERE \"Id\" = {character.Id}"));
        Assert.Equal("CK_Characters_AdvancedClass", unknown.ConstraintName);

        var bar = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlAsync($"UPDATE \"Characters\" SET \"Skillbar\" = ARRAY['a']::text[] WHERE \"Id\" = {character.Id}"));
        Assert.Equal("CK_Characters_Skillbar", bar.ConstraintName);

        var rank = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlAsync($"INSERT INTO \"CharacterSkills\" VALUES ({character.Id}, 'a', 11, ARRAY[]::text[])"));
        Assert.Equal("CK_CharacterSkills_Rank", rank.ConstraintName);
    }

    [Fact]
    public async Task A_stale_version_returns_a_409_problem_and_changes_nothing()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = await SetLevelAsync(client, (await NewOwnedCharacterAsync(client)).Character, 10);
        var first = (await (await WriteSkillsAsync(client, character.Id, FullState(character.Version), ServerKey)).Content.ReadFromJsonAsync<SkillStateResponse>())!;

        var stale = await WriteSkillsAsync(client, character.Id, FullState(character.Version, null), ServerKey);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("application/problem+json", stale.Content.Headers.ContentType?.MediaType);
        var stored = await StoredStateAsync(factory, character.Id);
        Assert.Equal((AdvancedBranch.BranchA, first.Version, 6), (stored.Character.AdvancedClass!.Value, stored.Character.Version, stored.Skills.Count));
    }

    [Fact]
    public async Task Skill_and_progress_writes_share_the_version()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;

        // A skill write makes the version a progress server holds stale...
        var skills = (await (await WriteSkillsAsync(client, character.Id, FullState(character.Version, null), ServerKey)).Content.ReadFromJsonAsync<SkillStateResponse>())!;
        var staleProgress = await WriteProgressAsync(client, character.Id, new { level = 2, xp = 0L, currency = 0L, version = character.Version });
        Assert.Equal(HttpStatusCode.Conflict, staleProgress.StatusCode);

        // ...and a progress write makes the version a skill server holds stale.
        var progress = await WriteProgressAsync(client, character.Id, new { level = 2, xp = 0L, currency = 0L, version = skills.Version });
        Assert.Equal(HttpStatusCode.OK, progress.StatusCode);
        var staleSkills = await WriteSkillsAsync(client, character.Id, FullState(skills.Version, null), ServerKey);
        Assert.Equal(HttpStatusCode.Conflict, staleSkills.StatusCode);
    }

    [Fact]
    public async Task A_skill_write_with_an_unchanged_state_still_takes_a_new_version()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        var empty = new { advancedClass = (string?)null, skills = Array.Empty<object>(), skillbar = Array.Empty<object>(), version = character.Version };

        var response = await WriteSkillsAsync(client, character.Id, empty, ServerKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual(character.Version, (await response.Content.ReadFromJsonAsync<SkillStateResponse>())!.Version);
    }

    [Fact]
    public async Task Parallel_skill_writes_with_the_same_version_give_one_200_and_409s()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        for (var round = 0; round < 10; round++)
        {
            var character = (await NewOwnedCharacterAsync(client)).Character;

            // Every write inserts the same skill row at its own rank, so two writes racing on its key, or a mix of two
            // writes, would show.
            var responses = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => WriteSkillsAsync(client, character.Id, new
            {
                advancedClass = (string?)null,
                skills = new[] { new { skillId = "warrior.launcher", rank = i, modifiers = Array.Empty<string>() } },
                skillbar = new[] { new { slot = i, skillId = "warrior.launcher" } },
                version = character.Version,
            }, ServerKey)));

            var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.All(responses.Where(r => r != winner), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
            var written = (await winner.Content.ReadFromJsonAsync<SkillStateResponse>())!;
            var stored = await StoredStateAsync(factory, character.Id);
            Assert.Equal(written.Skills.Single().Rank, Assert.Single(stored.Skills).Rank);
            Assert.Equal(written.Skillbar.Single().Slot, Array.FindIndex(stored.Character.Skillbar, id => id is not null) + 1);
            Assert.Equal(written.Version, stored.Character.Version);
        }
    }

    [Fact]
    public async Task A_skill_write_for_an_unknown_character_returns_404()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();

        var response = await WriteSkillsAsync(client, Guid.NewGuid(), FullState(1u, null), ServerKey);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Deleting_a_character_deletes_its_skill_state()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (token, character) = await NewOwnedCharacterAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await WriteSkillsAsync(client, character.Id, FullState(character.Version, null), ServerKey)).StatusCode);

        var delete = new HttpRequestMessage(HttpMethod.Delete, $"/characters/{character.Id}");
        delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(delete)).StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().CharacterSkills.AnyAsync(s => s.CharacterId == character.Id));
    }

    [Fact]
    public async Task The_contract_lists_the_advanced_class_values_and_null()
    {
        await using var factory = new BackendFactory();
        using var document = JsonDocument.Parse(await factory.CreateClient().GetStringAsync("/openapi/v1.json"));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        var request = schemas.GetProperty("SkillStateRequest").GetProperty("properties").GetProperty("advancedClass");
        Assert.Equal(new string?[] { "BranchA", "BranchB", null }, request.GetProperty("enum").EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? null : e.GetString()));
        Assert.Equal(["null", "string"], request.GetProperty("type").EnumerateArray().Select(e => e.GetString()).Order());
        Assert.Equal(["Warrior"], schemas.GetProperty("CharacterClass").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("string", schemas.GetProperty("CharacterClass").GetProperty("type").GetString());
    }

    private static string Json(SkillStateResponse state) => JsonSerializer.Serialize(state);

    private static string NewName() => "n" + Guid.NewGuid().ToString("N")[..11];

    private async Task<BackendFactory> StartAsync()
    {
        var factory = new BackendFactory(postgres.ConnectionString, new Dictionary<string, string?>
        {
            ["Auth:DevLogin:Enabled"] = "true",
            ["GameServers:Keys:0"] = ServerKey,
        });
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

    private static async Task<CharacterResponse> SetLevelAsync(HttpClient client, CharacterResponse character, int level)
    {
        var response = await WriteProgressAsync(client, character.Id, new { level, xp = 0L, currency = 0L, version = character.Version });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CharacterResponse>())!;
    }

    private static async Task<uint> ReadVersionAsync(HttpClient client, Guid id) =>
        (await (await ReadSkillsAsync(client, id, serverKey: ServerKey)).Content.ReadFromJsonAsync<SkillStateResponse>())!.Version;

    private static Task<HttpResponseMessage> WriteProgressAsync(HttpClient client, Guid id, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/characters/{id}/progress") { Content = JsonContent.Create(body) };
        request.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> WriteSkillsAsync(HttpClient client, Guid id, object body, string? serverKey = null, string? token = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/characters/{id}/skills") { Content = JsonContent.Create(body) };
        Authorize(request, serverKey, token);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> WriteRawSkillsAsync(HttpClient client, Guid id, string body, string mediaType)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/characters/{id}/skills") { Content = new StringContent(body, Encoding.UTF8, mediaType) };
        Authorize(request, ServerKey, null);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> ReadSkillsAsync(HttpClient client, Guid id, string? serverKey = null, string? token = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/characters/{id}/skills");
        Authorize(request, serverKey, token);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> ReadCharacterAsync(HttpClient client, Guid id, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/characters/{id}");
        Authorize(request, null, token);
        return client.SendAsync(request);
    }

    private static void Authorize(HttpRequestMessage request, string? serverKey, string? token)
    {
        if (serverKey is not null)
        {
            request.Headers.Add(GameServerAuthenticationHandler.HeaderName, serverKey);
        }
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    private static async Task<(Character Character, List<CharacterSkill> Skills)> StoredStateAsync(BackendFactory factory, Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        var character = await db.Characters.AsNoTracking().SingleAsync(c => c.Id == id);
        var skills = await db.CharacterSkills.AsNoTracking().Where(s => s.CharacterId == id).ToListAsync();
        return (character, skills);
    }

    private static async Task AssertUnchangedAsync(BackendFactory factory, Guid id, uint version)
    {
        var stored = await StoredStateAsync(factory, id);
        Assert.Equal(version, stored.Character.Version);
    }
}
