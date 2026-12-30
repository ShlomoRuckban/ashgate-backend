using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Data;
using Ashgate.Backend.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Ashgate.Backend.Characters;

// Player endpoints for the caller's own characters. Another account's character is a 404, the same as a missing one.
// Game servers can read any character and are the only callers that write progress.
public static class CharacterEndpoints
{
    private const string NameIndex = "IX_Characters_NameKey";

    public static void MapCharacterEndpoints(this IEndpointRouteBuilder app)
    {
        var characters = app.MapGroup("/characters").WithTags("Characters").RequireAuthorization();
        characters.MapGet("/", List).Produces(StatusCodes.Status401Unauthorized);
        characters.MapPost("/", Create)
            .WithJsonBody<CreateCharacterRequest>()
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        characters.MapGet("/{id:guid}", Get)
            .RequireAuthorization(AuthPolicies.PlayerOrGameServer)
            .Produces(StatusCodes.Status401Unauthorized);
        characters.MapDelete("/{id:guid}", Delete).Produces(StatusCodes.Status401Unauthorized);
        characters.MapPut("/{id:guid}/progress", SetProgress)
            .RequireAuthorization(AuthPolicies.GameServer)
            .WithJsonBody<ProgressRequest>()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<Ok<CharacterResponse[]>> List(HttpContext http, AshgateDbContext db, CancellationToken ct)
    {
        var accountId = SessionAuthenticationHandler.AccountId(http.User);
        var characters = await db.Characters
            .AsNoTracking()
            .Where(c => c.AccountId == accountId)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.NameKey)
            .ToArrayAsync(ct);
        return TypedResults.Ok(characters.Select(CharacterResponse.From).ToArray());
    }

    private static async Task<Results<Created<CharacterResponse>, ValidationProblem, ProblemHttpResult, ChallengeHttpResult>> Create(
        HttpContext http, AshgateDbContext db, IOptions<CharacterOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var request = await JsonBody.ReadAsync<CreateCharacterRequest>(http.Request, ct);
        if (request is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["body"] = [$"Expected a JSON object with \"name\" and \"class\", class one of (exact case): {string.Join(", ", Enum.GetNames<CharacterClass>())}."],
            });
        }
        // The class needs no check here: the converter only reads the exact names the contract lists.
        var nameError = CharacterNames.Validate(request.Name);
        if (nameError is not null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [nameError] });
        }

        var accountId = SessionAuthenticationHandler.AccountId(http.User);
        var limit = options.Value.MaxPerAccount;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Locks the account row so parallel creates for one account can't pass the limit check together.
        var account = await db.Accounts
            .FromSql($"SELECT * FROM \"Accounts\" WHERE \"Id\" = {accountId} FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);
        if (account is null)
        {
            return TypedResults.Challenge();
        }
        if (await db.Characters.CountAsync(c => c.AccountId == accountId, ct) >= limit)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                title: "Character limit reached.",
                detail: $"An account can have at most {limit} characters.");
        }

        var character = new Character
        {
            AccountId = accountId,
            Name = request.Name,
            NameKey = CharacterNames.Key(request.Name),
            Class = request.Class,
            Level = CharacterLimits.MinLevel,
            // PostgreSQL keeps microseconds, so the create response matches later reads.
            CreatedAt = TruncateToMicroseconds(clock.GetUtcNow()),
        };
        db.Characters.Add(character);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: NameIndex })
        {
            // No pre-check: the unique index decides, so a race between two creates is a 409 too.
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Name taken.",
                detail: $"A character named '{request.Name}' already exists (names ignore case).");
        }

        return TypedResults.Created($"/characters/{character.Id}", CharacterResponse.From(character));
    }

    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset time) =>
        time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));

    // A game server reads any character; a player only their own.
    private static async Task<Results<Ok<CharacterResponse>, NotFound>> Get(Guid id, HttpContext http, AshgateDbContext db, CancellationToken ct)
    {
        var query = db.Characters.AsNoTracking().Where(c => c.Id == id);
        if (!AuthPolicies.IsGameServer(http.User))
        {
            var accountId = SessionAuthenticationHandler.AccountId(http.User);
            query = query.Where(c => c.AccountId == accountId);
        }
        var character = await query.SingleOrDefaultAsync(ct);
        return character is null ? TypedResults.NotFound() : TypedResults.Ok(CharacterResponse.From(character));
    }

    // Game servers only. The request carries the version the server read; a newer one in the database is a 409.
    private static async Task<Results<Ok<CharacterResponse>, ValidationProblem, NotFound, ProblemHttpResult>> SetProgress(
        Guid id, HttpRequest http, AshgateDbContext db, CancellationToken ct)
    {
        var request = await JsonBody.ReadAsync<ProgressRequest>(http, ct);
        if (request is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["body"] = ["Expected a JSON object with integer \"level\", \"xp\", \"currency\" and \"version\"."],
            });
        }
        var errors = ValidateProgress(request);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var character = await db.Characters.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (character is null)
        {
            return TypedResults.NotFound();
        }
        if (character.Version != request.Version)
        {
            return StaleVersion();
        }
        if (character.AdvancedClass is not null && request.Level < CharacterLimits.AdvancedClassLevel)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                title: "Level too low for the advanced class.",
                detail: $"The character has an advanced class, which needs level {CharacterLimits.AdvancedClassLevel} or more. Clear it with a skill write first.");
        }
        character.Level = request.Level;
        character.Xp = request.Xp;
        character.Currency = request.Currency;
        // Forces the UPDATE even when nothing changed; EF would skip it, and a racing write would go unnoticed.
        db.Entry(character).Property(c => c.Level).IsModified = true;
        try
        {
            // The UPDATE matches on the version read above, so a write that lands in between is caught here.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return StaleVersion();
        }
        return TypedResults.Ok(CharacterResponse.From(character));
    }

    private static Dictionary<string, string[]> ValidateProgress(ProgressRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Level is < CharacterLimits.MinLevel or > CharacterLimits.MaxLevel)
        {
            errors["level"] = [$"Level must be {CharacterLimits.MinLevel} to {CharacterLimits.MaxLevel}."];
        }
        if (request.Xp < 0)
        {
            errors["xp"] = ["XP can't be negative."];
        }
        if (request.Currency < 0)
        {
            errors["currency"] = ["Currency can't be negative."];
        }
        return errors;
    }

    internal static ProblemHttpResult StaleVersion() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Character changed.",
        detail: "The character was written or deleted since this version was read. Read it again and retry.");

    private static async Task<Results<NoContent, NotFound>> Delete(Guid id, HttpContext http, AshgateDbContext db, CancellationToken ct)
    {
        var accountId = SessionAuthenticationHandler.AccountId(http.User);
        var deleted = await db.Characters.Where(c => c.Id == id && c.AccountId == accountId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }
}

// Both fields must be present (JsonRequired); a null or missing value is a 400. A null name passes binding and fails validation.
public sealed record CreateCharacterRequest([property: JsonRequired] string Name, [property: JsonRequired] CharacterClass Class);

// Version changes with every write of the character; progress and skill writes send back the one they read.
// AdvancedClass is an AdvancedBranch name (BranchA, BranchB) or null; a plain string here since contract v1 shipped it so.
// AccountId is the owner: a game server compares it with the account its session check returned.
public sealed record CharacterResponse(
    Guid Id, Guid AccountId, string Name, CharacterClass Class, string? AdvancedClass, int Level, long Xp, long Currency, DateTimeOffset CreatedAt, uint Version)
{
    public static CharacterResponse From(Character c) =>
        new(c.Id, c.AccountId, c.Name, c.Class, c.AdvancedClass?.ToString(), c.Level, c.Xp, c.Currency, c.CreatedAt, c.Version);
}

// Every field is required. Numbers in strings are refused by the app's strict JSON number handling (Program.cs).
public sealed record ProgressRequest(
    [property: JsonRequired, Range(CharacterLimits.MinLevel, CharacterLimits.MaxLevel)] int Level,
    [property: JsonRequired, Range(typeof(long), "0", "9223372036854775807")] long Xp,
    [property: JsonRequired, Range(typeof(long), "0", "9223372036854775807")] long Currency,
    [property: JsonRequired] uint Version);
