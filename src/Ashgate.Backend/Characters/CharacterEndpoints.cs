using Ashgate.Backend.Auth;
using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Ashgate.Backend.Characters;

// Player endpoints for the caller's own characters. Another account's character is a 404, the same as a missing one.
public static class CharacterEndpoints
{
    private const string NameIndex = "IX_Characters_NameKey";

    public static void MapCharacterEndpoints(this IEndpointRouteBuilder app)
    {
        var characters = app.MapGroup("/characters").WithTags("Characters").RequireAuthorization();
        characters.MapGet("/", List).Produces(StatusCodes.Status401Unauthorized);
        characters.MapPost("/", Create).Produces(StatusCodes.Status401Unauthorized);
        characters.MapGet("/{id:guid}", Get).Produces(StatusCodes.Status401Unauthorized);
        characters.MapDelete("/{id:guid}", Delete).Produces(StatusCodes.Status401Unauthorized);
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

    private static async Task<Results<Created<CharacterResponse>, ValidationProblem, Conflict<ProblemDetails>, UnprocessableEntity<ProblemDetails>, UnauthorizedHttpResult>> Create(
        [FromBody] CreateCharacterRequest request, HttpContext http, AshgateDbContext db, IOptions<CharacterOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var nameError = CharacterNames.Validate(request.Name);
        if (nameError is not null)
        {
            errors["name"] = [nameError];
        }
        if (request.Class is not { } characterClass || !Enum.IsDefined(characterClass))
        {
            errors["class"] = [$"Class must be one of: {string.Join(", ", Enum.GetNames<CharacterClass>())}."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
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
            return TypedResults.Unauthorized();
        }
        if (await db.Characters.CountAsync(c => c.AccountId == accountId, ct) >= limit)
        {
            return TypedResults.UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = "Character limit reached.",
                Detail = $"An account can have at most {limit} characters.",
            });
        }

        var character = new Character
        {
            AccountId = accountId,
            Name = request.Name!,
            NameKey = CharacterNames.Key(request.Name!),
            Class = request.Class!.Value,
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
            return TypedResults.Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Name taken.",
                Detail = $"A character named '{request.Name}' already exists (names ignore case).",
            });
        }

        return TypedResults.Created($"/characters/{character.Id}", CharacterResponse.From(character));
    }

    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset time) =>
        time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));

    private static async Task<Results<Ok<CharacterResponse>, NotFound>> Get(Guid id, HttpContext http, AshgateDbContext db, CancellationToken ct)
    {
        var accountId = SessionAuthenticationHandler.AccountId(http.User);
        var character = await db.Characters.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.AccountId == accountId, ct);
        return character is null ? TypedResults.NotFound() : TypedResults.Ok(CharacterResponse.From(character));
    }

    private static async Task<Results<NoContent, NotFound>> Delete(Guid id, HttpContext http, AshgateDbContext db, CancellationToken ct)
    {
        var accountId = SessionAuthenticationHandler.AccountId(http.User);
        var deleted = await db.Characters.Where(c => c.Id == id && c.AccountId == accountId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }
}

public sealed record CreateCharacterRequest(string? Name, CharacterClass? Class);

public sealed record CharacterResponse(
    Guid Id, string Name, CharacterClass Class, string? AdvancedClass, int Level, long Xp, long Currency, DateTimeOffset CreatedAt)
{
    public static CharacterResponse From(Character c) =>
        new(c.Id, c.Name, c.Class, c.AdvancedClass, c.Level, c.Xp, c.Currency, c.CreatedAt);
}
