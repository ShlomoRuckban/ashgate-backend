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
    }

    private static async Task<Results<Ok<AccountResponse>, UnauthorizedHttpResult>> Me(
        HttpContext http, AshgateDbContext db, CancellationToken ct)
    {
        var accountId = SessionAuthenticationHandler.AccountId(http.User);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct);
        return account is null ? TypedResults.Unauthorized() : TypedResults.Ok(AccountResponse.From(account));
    }
}

public sealed record AccountResponse(Guid Id, string Name, DateTimeOffset CreatedAt)
{
    public static AccountResponse From(Account account) => new(account.Id, account.Name, account.CreatedAt);
}
