using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Characters;
using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Ashgate.Backend.Accounts;

// Moderators and Admins, with their own session. The account is named by one of its characters, the name a Moderator sees in the game.
public static class BanEndpoints
{
    public static void MapBanEndpoints(this IEndpointRouteBuilder app)
    {
        var bans = app.MapGroup("/accounts/bans").WithTags("Accounts").RequireAuthorization(AuthPolicies.Moderator);
        bans.MapPut("/{characterName}", Ban).WithJsonBody<BanRequest>().ProducesBanErrors();
        bans.MapDelete("/{characterName}", Unban).ProducesBanErrors();
    }

    private static RouteHandlerBuilder ProducesBanErrors(this RouteHandlerBuilder builder) =>
        builder.WithDescription("403 with a body: the caller may not ban or unban that account. 403 without a body: the caller is neither a Moderator nor an Admin.")
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

    // Replaces the account's ban, if it has one.
    private static async Task<Results<Ok<BanResponse>, ValidationProblem, ProblemHttpResult>> Ban(
        string characterName, HttpContext http, AshgateDbContext db, TimeProvider clock, ILogger<AccountBan> logger, CancellationToken ct)
    {
        var request = await JsonBody.ReadAsync<BanRequest>(http.Request, ct);
        if (request is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["body"] = ["Expected a JSON object with \"until\" (a time, or null for a ban without an end) and optionally \"reason\"."],
            });
        }
        var now = Timestamps.TruncateToMicroseconds(clock.GetUtcNow());
        DateTimeOffset? until = request.Until is { } end ? Timestamps.TruncateToMicroseconds(new DateTimeOffset(end.ToUniversalTime())) : null;
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        var errors = new Dictionary<string, string[]>();
        if (request.Until is { Kind: DateTimeKind.Unspecified })
        {
            errors["until"] = ["The ban's end needs a time zone, such as Z or +02:00."];
        }
        else if (until <= now)
        {
            errors["until"] = ["The ban's end must be in the future."];
        }
        if (reason is not null && (reason.Length > AccountBan.ReasonMaxLength || reason.Any(char.IsControl)))
        {
            errors["reason"] = [$"Reason must be at most {AccountBan.ReasonMaxLength} characters, without line breaks or other control characters."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (target, refusal) = await LockTargetAsync(characterName, http, db, ct);
        if (target is null)
        {
            return refusal!;
        }
        var ban = await db.AccountBans.SingleOrDefaultAsync(b => b.AccountId == target.AccountId, ct);
        if (ban is null)
        {
            ban = new AccountBan { AccountId = target.AccountId };
            db.AccountBans.Add(ban);
        }
        ban.Until = until;
        ban.Reason = reason;
        ban.BannedByAccountId = SessionAuthenticationHandler.AccountId(http.User);
        ban.CreatedAt = now;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        // The table keeps only the latest ban, so the log is the history.
        logger.LogInformation("Account {AccountId} banned until {Until} by account {BannedBy}", ban.AccountId, until?.ToString("O") ?? "it is lifted", ban.BannedByAccountId);
        return TypedResults.Ok(new BanResponse(target.CharacterName, until, reason));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Unban(
        string characterName, HttpContext http, AshgateDbContext db, TimeProvider clock, ILogger<AccountBan> logger, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (target, refusal) = await LockTargetAsync(characterName, http, db, ct);
        if (target is null)
        {
            return refusal!;
        }
        var ban = await db.AccountBans.SingleOrDefaultAsync(b => b.AccountId == target.AccountId, ct);
        if (ban is null || !ban.IsActive(clock.GetUtcNow()))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not banned.", detail: "The character's account isn't banned.");
        }
        db.AccountBans.Remove(ban);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogInformation("Account {AccountId} unbanned by account {UnbannedBy}", target.AccountId, SessionAuthenticationHandler.AccountId(http.User));
        return TypedResults.NoContent();
    }

    // The named character's account, its row locked so its role can't change before the ban is written, or why the caller can't touch it.
    private static async Task<(BanTarget? Target, ProblemHttpResult? Refusal)> LockTargetAsync(
        string characterName, HttpContext http, AshgateDbContext db, CancellationToken ct)
    {
        var key = CharacterNames.Key(characterName);
        var character = CharacterNames.Validate(characterName) is null
            ? await db.Characters.AsNoTracking().Where(c => c.NameKey == key).Select(c => new { c.AccountId, c.Name }).SingleOrDefaultAsync(ct)
            : null;
        if (character is null)
        {
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such character.", detail: "No character has that name."));
        }
        var account = await db.Accounts
            .FromSql($"SELECT * FROM \"Accounts\" WHERE \"Id\" = {character.AccountId} FOR UPDATE")
            .AsNoTracking()
            .SingleAsync(ct);
        var allowed = account.Role == AccountRole.Player || (account.Role != AccountRole.Admin && http.User.IsInRole(nameof(AccountRole.Admin)));
        return allowed
            ? (new BanTarget(character.AccountId, character.Name), null)
            : (null, TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Not allowed.",
                detail: "A Moderator may ban and unban only Players. An Admin may ban and unban anyone except Admins."));
    }

    private sealed record BanTarget(Guid AccountId, string CharacterName);
}

// Until must be present, so leaving it out by mistake can't ban for good; null means no end.
// A DateTime, because it shows a missing time zone; a DateTimeOffset would silently take the backend PC's.
public sealed record BanRequest(
    [property: JsonRequired] DateTime? Until,
    [property: MaxLength(AccountBan.ReasonMaxLength)] string? Reason = null);

public sealed record BanResponse(string CharacterName, DateTimeOffset? Until, string? Reason);
