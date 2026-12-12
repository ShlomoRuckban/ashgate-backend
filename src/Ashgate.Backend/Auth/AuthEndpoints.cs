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
        auth.MapPost("/dev-login", DevLogin);
        auth.MapPost("/logout", Logout).RequireAuthorization().Produces(StatusCodes.Status401Unauthorized);
    }

    // Name-only login for development. The first login creates the account; later logins reuse it.
    private static async Task<Results<Ok<LoginResponse>, ValidationProblem, NotFound>> DevLogin(
        DevLoginRequest request, IOptions<AuthOptions> options, AshgateDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!options.Value.DevLogin.Enabled)
        {
            return TypedResults.NotFound();
        }
        var error = AccountNames.Validate(request.Name);
        if (error is not null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [error] });
        }

        var now = clock.GetUtcNow();
        var account = await FindOrCreateAccountAsync(db, request.Name!, now, ct);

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

    private static async Task<Account> FindOrCreateAccountAsync(AshgateDbContext db, string name, DateTimeOffset now, CancellationToken ct)
    {
        var key = AccountNames.Key(name);
        var existing = await db.Accounts.SingleOrDefaultAsync(a => a.NameKey == key, ct);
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
            return await db.Accounts.SingleAsync(a => a.NameKey == key, ct);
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
}

public sealed record DevLoginRequest(string? Name);

public sealed record LoginResponse(string Token, DateTimeOffset ExpiresAt, AccountResponse Account);
