using System.Text.Json;
using Ashgate.Backend.Accounts;
using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Npgsql;

namespace Ashgate.Backend.Auth;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/auth").WithTags("Auth");
        // The body is read inside the handler, after the Enabled check, so a disabled dev login is a 404 whatever the body.
        // Accepts<T>() would make routing answer 415 first, so the contract gets the body from a transformer instead.
        auth.MapPost("/dev-login", DevLogin).AddOpenApiOperationTransformer(async (operation, context, ct) =>
        {
            context.Document!.AddComponent(nameof(DevLoginRequest), await context.GetOrCreateSchemaAsync(typeof(DevLoginRequest), null, ct));
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/json"] = new() { Schema = new OpenApiSchemaReference(nameof(DevLoginRequest), context.Document) },
                },
            };
        });
        auth.MapPost("/logout", Logout).RequireAuthorization().Produces(StatusCodes.Status401Unauthorized);
    }

    // Name-only login for development. The first login creates the account; later logins reuse it.
    private static async Task<Results<Ok<LoginResponse>, ValidationProblem, NotFound>> DevLogin(
        HttpRequest http, IOptions<AuthOptions> options, AshgateDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!options.Value.DevLogin.Enabled)
        {
            return TypedResults.NotFound();
        }
        var request = await ReadBodyAsync(http, ct);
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
        if (IsBootstrapAdmin(options.Value, account))
        {
            account.Role = AccountRole.Admin;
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

    private static async Task<DevLoginRequest?> ReadBodyAsync(HttpRequest http, CancellationToken ct)
    {
        if (!http.HasJsonContentType())
        {
            return null;
        }
        try
        {
            return await http.ReadFromJsonAsync<DevLoginRequest>(ct);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException e) when (e.InnerException is ArgumentException)
        {
            // An unknown charset in the Content-Type.
            return null;
        }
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
