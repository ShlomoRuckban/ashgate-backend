using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Ashgate.Backend.Accounts;

// The 403 a login and a game server's session check give for a banned account.
public sealed class BannedProblem : ProblemDetails
{
    // Null for a ban without an end.
    public required DateTimeOffset? BannedUntil { get; init; }

    public required string? Reason { get; init; }

    public static ProblemHttpResult For(AccountBan ban) => TypedResults.Problem(new BannedProblem
    {
        Status = StatusCodes.Status403Forbidden,
        Title = "Account banned.",
        Detail = "The account is banned and can't log in or play until the ban ends or is lifted.",
        BannedUntil = ban.Until,
        Reason = ban.Reason,
    });
}
