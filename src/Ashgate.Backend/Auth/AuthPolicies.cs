using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Authorization;

namespace Ashgate.Backend.Auth;

public static class AuthPolicies
{
    public static readonly AuthorizationPolicy Admin = new AuthorizationPolicyBuilder(SessionAuthenticationHandler.SchemeName)
        .RequireAuthenticatedUser()
        .RequireRole(nameof(AccountRole.Admin))
        .Build();

    // Whether an endpoint needs a session; the session handler and the contract's Session marking both use this.
    // Every RequireAuthorization form (none, a policy name, object or lambda) adds IAuthorizeData. A fallback policy wouldn't, and none is set.
    public static bool RequiresSession(EndpointMetadataCollection? metadata) =>
        metadata?.GetMetadata<IAuthorizeData>() is not null && metadata.GetMetadata<IAllowAnonymous>() is null;
}
