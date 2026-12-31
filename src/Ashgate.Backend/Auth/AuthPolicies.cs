using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;

namespace Ashgate.Backend.Auth;

// Two kinds of caller: players (a session, the default scheme) and game servers (a server key).
// Plain RequireAuthorization() uses the default policy, which only authenticates the session scheme: players only.
public static class AuthPolicies
{
    public const string CallerClaim = "caller";
    public const string PlayerCaller = "Player";
    public const string GameServerCaller = "GameServer";

    public static readonly AuthorizationPolicy Admin = new AuthorizationPolicyBuilder(SessionAuthenticationHandler.SchemeName)
        .RequireAuthenticatedUser()
        .RequireRole(nameof(AccountRole.Admin))
        .Build();

    public static readonly AuthorizationPolicy Moderator = new AuthorizationPolicyBuilder(SessionAuthenticationHandler.SchemeName)
        .RequireAuthenticatedUser()
        .RequireRole(nameof(AccountRole.Moderator), nameof(AccountRole.Admin))
        .Build();

    // Server only. The session scheme is authenticated too, so a player gets 403 rather than 401.
    public static readonly AuthorizationPolicy GameServer = new AuthorizationPolicyBuilder(
            SessionAuthenticationHandler.SchemeName, GameServerAuthenticationHandler.SchemeName)
        .RequireAuthenticatedUser()
        .RequireClaim(CallerClaim, GameServerCaller)
        .Build();

    public static readonly AuthorizationPolicy PlayerOrGameServer = new AuthorizationPolicyBuilder(
            SessionAuthenticationHandler.SchemeName, GameServerAuthenticationHandler.SchemeName)
        .RequireAuthenticatedUser()
        .Build();

    public static bool IsGameServer(System.Security.Claims.ClaimsPrincipal user) => user.HasClaim(CallerClaim, GameServerCaller);

    // Whether an endpoint needs authorization at all; the session handler skips anonymous endpoints with this.
    // Every RequireAuthorization form (none, a policy name, object or lambda) adds IAuthorizeData. A fallback policy wouldn't, and none is set.
    public static bool RequiresAuthorization(EndpointMetadataCollection? metadata) =>
        metadata?.GetMetadata<IAuthorizeData>() is not null && metadata.GetMetadata<IAllowAnonymous>() is null;

    // The policy the authorization middleware applies to an endpoint, or null when it needs none.
    public static async Task<AuthorizationPolicy?> EffectivePolicyAsync(IAuthorizationPolicyProvider provider, EndpointMetadataCollection metadata) =>
        RequiresAuthorization(metadata)
            ? await AuthorizationPolicy.CombineAsync(provider, metadata.GetOrderedMetadata<IAuthorizeData>(), metadata.GetOrderedMetadata<AuthorizationPolicy>())
            : null;

    // The schemes a caller can pass the policy with: the ones it authenticates (the session by default), minus kinds of caller it refuses.
    public static IReadOnlyList<string> AcceptedSchemes(AuthorizationPolicy? policy)
    {
        if (policy is null)
        {
            return [];
        }
        IEnumerable<string> schemes = policy.AuthenticationSchemes.Count == 0 ? [SessionAuthenticationHandler.SchemeName] : policy.AuthenticationSchemes;
        foreach (var requirement in policy.Requirements.OfType<ClaimsAuthorizationRequirement>().Where(r => r.ClaimType == CallerClaim))
        {
            schemes = schemes.Where(s => requirement.AllowedValues?.Contains(CallerOf(s)) ?? true);
        }
        return schemes.Distinct().ToArray();
    }

    private static string CallerOf(string scheme) =>
        scheme == GameServerAuthenticationHandler.SchemeName ? GameServerCaller : PlayerCaller;
}
