using System.Text.Json.Serialization;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Ashgate.Backend.Accounts;

public static class AccountEndpoints
{
    public static void MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var accounts = app.MapGroup("/accounts").WithTags("Accounts");
        accounts.MapGet("/me", Me).RequireAuthorization().Produces(StatusCodes.Status401Unauthorized);

        var admin = accounts.MapGroup("").RequireAuthorization(AuthPolicies.Admin);
        admin.MapGet("", List).ProducesAdminErrors();
        admin.MapPut("/{id:guid}/role", ChangeRole).WithJsonBody<RoleChangeRequest>().ProducesAdminErrors().ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static RouteHandlerBuilder ProducesAdminErrors(this RouteHandlerBuilder builder) =>
        builder.Produces(StatusCodes.Status401Unauthorized).Produces(StatusCodes.Status403Forbidden);

    private static async Task<Results<Ok<AccountResponse>, UnauthorizedHttpResult>> Me(
        HttpContext http, AshgateDbContext db, CancellationToken ct)
    {
        var accountId = SessionAuthenticationHandler.AccountId(http.User);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct);
        return account is null ? TypedResults.Unauthorized() : TypedResults.Ok(AccountResponse.From(account));
    }

    // Admin only. Every account with its role, by name.
    private static async Task<Ok<AccountResponse[]>> List(AshgateDbContext db, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().OrderBy(a => a.NameKey).ToArrayAsync(ct);
        return TypedResults.Ok(accounts.Select(AccountResponse.From).ToArray());
    }

    // Admin only. The last Admin can't be demoted.
    private static async Task<Results<Ok<AccountResponse>, ValidationProblem, NotFound, ProblemHttpResult>> ChangeRole(
        Guid id, HttpRequest http, AshgateDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (await JsonBody.ReadAsync<RoleChangeRequest>(http, ct) is not { Role: var role })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["role"] = [$"Role must be one of: {string.Join(", ", Enum.GetNames<AccountRole>())}."],
            });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Locks the Admin rows, so two Admins demoting each other at once can't both pass the last-Admin check.
        var adminIds = await db.Database
            .SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM \"Accounts\" WHERE \"Role\" = {nameof(AccountRole.Admin)} FOR UPDATE")
            .ToListAsync(ct);

        // Locked too, so a ban can't land between the ban check below and the new role.
        var account = await db.Accounts
            .FromSql($"SELECT * FROM \"Accounts\" WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (account is null)
        {
            return TypedResults.NotFound();
        }
        if (account.Role == AccountRole.Admin && role != AccountRole.Admin && adminIds.Count <= 1)
        {
            return TypedResults.Problem("The last Admin can't be demoted.", statusCode: StatusCodes.Status409Conflict);
        }
        var ban = await db.AccountBans.AsNoTracking().SingleOrDefaultAsync(b => b.AccountId == id, ct);
        if (role == AccountRole.Admin && (ban?.IsActive(clock.GetUtcNow()) ?? false))
        {
            return TypedResults.Problem("A banned account can't become Admin, since nobody can unban an Admin. Unban it first.", statusCode: StatusCodes.Status409Conflict);
        }

        account.Role = role;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return TypedResults.Ok(AccountResponse.From(account));
    }
}

public sealed record AccountResponse(Guid Id, string Name, AccountRole Role, DateTimeOffset CreatedAt)
{
    public static AccountResponse From(Account account) => new(account.Id, account.Name, account.Role, account.CreatedAt);
}

// Role must be present (JsonRequired); its converter refuses null, numbers and anything but an exact name.
public sealed record RoleChangeRequest([property: JsonRequired] AccountRole Role);
