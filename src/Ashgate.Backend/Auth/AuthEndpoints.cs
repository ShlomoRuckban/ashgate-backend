using System.Text.Json.Serialization;
using Ashgate.Backend.Accounts;
using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Ashgate.Backend.Auth;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/auth").WithTags("Auth");
        // The body is read inside the handler, after the Enabled check, so a disabled dev login is a 404 whatever the body.
        auth.MapPost("/dev-login", DevLogin)
            .WithJsonBody<DevLoginRequest>()
            .Produces<BannedProblem>(StatusCodes.Status403Forbidden, "application/problem+json");
        auth.MapPost("/logout", Logout).RequireAuthorization().Produces(StatusCodes.Status401Unauthorized);
        auth.MapPost("/session-check", CheckSession)
            .RequireAuthorization(AuthPolicies.GameServer)
            .WithJsonBody<SessionCheckRequest>()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces<BannedProblem>(StatusCodes.Status403Forbidden, "application/problem+json")
            .WithDescription("403 with a body: the account is banned. 403 without a body: the caller isn't a game server.")
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    // Name-only login for development. The first login creates the account; later logins reuse it.
    private static async Task<Results<Ok<LoginResponse>, ValidationProblem, NotFound, ProblemHttpResult>> DevLogin(
        HttpRequest http, IOptions<AuthOptions> options, AshgateDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!options.Value.DevLogin.Enabled)
        {
            return TypedResults.NotFound();
        }
        var request = await JsonBody.ReadAsync<DevLoginRequest>(http, ct);
        if (request is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["Expected a JSON object like {\"name\": \"...\"}."] });
        }
        var error = AccountNames.Validate(request.Name);
        if (error is not null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [error] });
        }

        var now = clock.GetUtcNow();
        var account = await FindOrCreateAccountAsync(db, request.Name!, now, ct);
        if (account.Ban?.IsActive(now) ?? false)
        {
            return BannedProblem.For(account.Ban);
        }
        if (account.Role != AccountRole.Admin && IsBootstrapAdmin(options.Value, account)
            && await PromoteUnlessBannedAsync(db, account, now, ct) is { } ban)
        {
            return BannedProblem.For(ban);
        }

        // Drops this account's dead sessions so the table doesn't grow with every login.
        await db.Sessions
            .Where(s => s.AccountId == account.Id && (s.RevokedAt != null || s.ExpiresAt <= now))
            .ExecuteDeleteAsync(ct);

        var (token, hash) = SessionTokens.Create();
        var session = new Session
        {
            AccountId = account.Id,
            TokenHash = hash,
            CreatedAt = now,
            ExpiresAt = now + options.Value.SessionLifetime,
        };
        db.Sessions.Add(session);
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok(new LoginResponse(token, session.ExpiresAt, AccountResponse.From(account)));
    }

    // Applies on every login, so a listed account that was demoted becomes Admin again when it logs in.
    private static bool IsBootstrapAdmin(AuthOptions options, Account account) =>
        (options.BootstrapAdmins ?? []).Any(name => !string.IsNullOrWhiteSpace(name) && AccountNames.Key(name.Trim()) == account.NameKey);

    // Nobody can unban an Admin, so this locks the account like a ban does and checks again: a ban can't land in between.
    private static async Task<AccountBan?> PromoteUnlessBannedAsync(AshgateDbContext db, Account account, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Accounts\" WHERE \"Id\" = {account.Id} FOR UPDATE", ct);
        var ban = await db.AccountBans.AsNoTracking().SingleOrDefaultAsync(b => b.AccountId == account.Id, ct);
        if (ban?.IsActive(now) ?? false)
        {
            return ban;
        }
        account.Role = AccountRole.Admin;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return null;
    }

    private static async Task<Account> FindOrCreateAccountAsync(AshgateDbContext db, string name, DateTimeOffset now, CancellationToken ct)
    {
        var key = AccountNames.Key(name);
        var existing = await db.Accounts.Include(a => a.Ban).SingleOrDefaultAsync(a => a.NameKey == key, ct);
        if (existing is not null)
        {
            return existing;
        }

        var account = new Account { Name = name, NameKey = key, CreatedAt = now };
        db.Accounts.Add(account);
        try
        {
            await db.SaveChangesAsync(ct);
            return account;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another login created the same name first; use that account.
            db.ChangeTracker.Clear();
            return await db.Accounts.Include(a => a.Ban).SingleAsync(a => a.NameKey == key, ct);
        }
    }

    private static async Task<NoContent> Logout(HttpContext http, AshgateDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var sessionId = SessionAuthenticationHandler.SessionId(http.User);
        var now = clock.GetUtcNow();
        await db.Sessions
            .Where(s => s.Id == sessionId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        return TypedResults.NoContent();
    }

    // Game servers only: whose session a joining player's token is. A bad token is a 404, since a 401 means a bad server key.
    private static async Task<Results<Ok<SessionCheckResponse>, ValidationProblem, ProblemHttpResult>> CheckSession(
        HttpRequest http, AshgateDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (await JsonBody.ReadAsync<SessionCheckRequest>(http, ct) is not { Token: { } token })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["Expected a JSON object like {\"token\": \"...\"}."] });
        }
        var now = clock.GetUtcNow();
        var session = SessionTokens.TryHash(token, out var hash) ? await SessionLookup.FindAsync(db, hash, now, ct) : null;
        if (session is not null && session.IsBanned(now))
        {
            return BannedProblem.For(session.Ban!);
        }
        return session is null
            ? TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "No such session.",
                detail: "The session token is malformed, unknown, expired or logged out.")
            : TypedResults.Ok(new SessionCheckResponse(session.AccountId, session.Name, session.Role));
    }
}

public sealed record DevLoginRequest(string? Name);

// A null token passes binding; the handler refuses it.
public sealed record SessionCheckRequest([property: JsonRequired] string Token);

public sealed record SessionCheckResponse(Guid AccountId, string Name, AccountRole Role);

public sealed record LoginResponse(string Token, DateTimeOffset ExpiresAt, AccountResponse Account);
