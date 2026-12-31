using System.Security.Claims;
using System.Text.Encodings.Web;
using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Ashgate.Backend.Auth;

// Player sessions: "Authorization: Bearer <token>" from POST /auth/dev-login.
public sealed class SessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    TimeProvider clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Session";
    public const string SessionIdClaim = "sid";
    private const string BearerPrefix = "Bearer ";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // Anonymous endpoints such as /health never look up a session, so a stray token can't make them need the database.
        if (!AuthPolicies.RequiresAuthorization(Context.GetEndpoint()?.Metadata))
        {
            return AuthenticateResult.NoResult();
        }
        string? header = Request.Headers.Authorization;
        if (header is null || !header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }
        if (!SessionTokens.TryHash(header[BearerPrefix.Length..].Trim(), out var hash))
        {
            return AuthenticateResult.Fail("Malformed session token.");
        }

        // Resolved here, not in the constructor, so requests without a token, or to endpoints that need no login, never need a connection string.
        var db = Context.RequestServices.GetRequiredService<AshgateDbContext>();
        var now = clock.GetUtcNow();
        var session = await SessionLookup.FindAsync(db, hash, now, Context.RequestAborted);
        if (session is null)
        {
            return AuthenticateResult.Fail("Unknown, expired or revoked session token.");
        }

        // A plain 401, like a revoked session; logging in again says why.
        if (session.IsBanned(now))
        {
            return AuthenticateResult.Fail("The account is banned.");
        }

        // The role is read on every request, so a role change applies to the account's live sessions at once.
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, session.AccountId.ToString()),
                new Claim(SessionIdClaim, session.SessionId.ToString()),
                new Claim(ClaimTypes.Role, session.Role.ToString()),
                new Claim(AuthPolicies.CallerClaim, AuthPolicies.PlayerCaller),
            ],
            SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }

    public static Guid AccountId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static Guid SessionId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(SessionIdClaim)!);
}
