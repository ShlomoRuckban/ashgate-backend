using Ashgate.Backend.Auth;
using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Ashgate.Backend.Characters;

// A character's skill tree, skillbar and advanced class. The owner and game servers read it; only game servers write it,
// with the character's version, the same one progress writes use.
public static class SkillEndpoints
{
    public static void MapSkillEndpoints(this IEndpointRouteBuilder app)
    {
        var skills = app.MapGroup("/characters/{id:guid}/skills").WithTags("Characters");
        skills.MapGet("/", Get)
            .RequireAuthorization(AuthPolicies.PlayerOrGameServer)
            .Produces(StatusCodes.Status401Unauthorized);
        skills.MapPut("/", Set)
            .RequireAuthorization(AuthPolicies.GameServer)
            .WithJsonBody<SkillStateRequest>()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    // A game server reads any character's; a player only their own (another account's is a 404).
    private static async Task<Results<Ok<SkillStateResponse>, NotFound>> Get(Guid id, HttpContext http, AshgateDbContext db, CancellationToken ct)
    {
        var query = db.Characters.AsNoTracking().Where(c => c.Id == id);
        if (!AuthPolicies.IsGameServer(http.User))
        {
            var accountId = SessionAuthenticationHandler.AccountId(http.User);
            query = query.Where(c => c.AccountId == accountId);
        }
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var character = await query.SingleOrDefaultAsync(ct);
        if (character is null)
        {
            return TypedResults.NotFound();
        }
        var learned = await db.CharacterSkills.AsNoTracking().Where(s => s.CharacterId == id).ToListAsync(ct);
        return TypedResults.Ok(Response(character, learned));
    }

    // Replaces the whole skill state. A version that changed since the server read it is a 409, as for progress.
    private static async Task<Results<Ok<SkillStateResponse>, ValidationProblem, NotFound, ProblemHttpResult>> Set(
        Guid id, HttpRequest http, AshgateDbContext db, CancellationToken ct)
    {
        var request = await JsonBody.ReadAsync<SkillStateRequest>(http, ct);
        if (request is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["body"] = [$"Expected a JSON object with \"advancedClass\" (null or one of, exact case: {string.Join(", ", Enum.GetNames<AdvancedBranch>())}), "
                    + "\"skills\", \"skillbar\" and integer \"version\"."],
            });
        }
        var errors = SkillLimits.Validate(request);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Locks the row, so a parallel write waits here and then sees the new version. xmin isn't part of "*".
        var character = await db.Characters
            .FromSql($"SELECT *, xmin FROM \"Characters\" WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (character is null)
        {
            return TypedResults.NotFound();
        }
        if (character.Version != request.Version)
        {
            return CharacterEndpoints.StaleVersion();
        }
        if (request.AdvancedClass is not null && character.Level < CharacterLimits.AdvancedClassLevel)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                title: "Level too low for an advanced class.",
                detail: $"The character is level {character.Level}; an advanced class needs level {CharacterLimits.AdvancedClassLevel} or more.");
        }

        await db.CharacterSkills.Where(s => s.CharacterId == id).ExecuteDeleteAsync(ct);
        var learned = request.Skills.Select(s => new CharacterSkill
        {
            CharacterId = id,
            SkillId = s.SkillId,
            Rank = s.Rank,
            Modifiers = [.. s.Modifiers],
        }).ToList();
        db.CharacterSkills.AddRange(learned);
        character.AdvancedClass = request.AdvancedClass;
        var bar = new string?[SkillLimits.SlotCount];
        foreach (var entry in request.Skillbar)
        {
            bar[entry.Slot - 1] = entry.SkillId;
        }
        character.Skillbar = bar;
        // Forces the UPDATE, and so a new version, even when only the skill rows changed.
        db.Entry(character).Property(c => c.Level).IsModified = true;
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CharacterEndpoints.StaleVersion();
        }
        return TypedResults.Ok(Response(character, learned));
    }

    private static SkillStateResponse Response(Character character, IEnumerable<CharacterSkill> learned) => new(
        character.AdvancedClass,
        learned.OrderBy(s => s.SkillId, StringComparer.Ordinal).Select(s => new LearnedSkillState(s.SkillId, s.Rank, [.. s.Modifiers])).ToArray(),
        character.Skillbar.Select((skillId, i) => (skillId, slot: i + 1))
            .Where(s => s.skillId is not null)
            .Select(s => new SkillbarSlot(s.slot, s.skillId!))
            .ToArray(),
        character.Version);
}
