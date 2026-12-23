using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Ashgate.Backend.Auth;

// Puts the session and game server schemes in the contract and marks each endpoint with the schemes its policy accepts.
public static class OpenApiSecurity
{
    public static void AddSecuritySchemes(this OpenApiOptions options)
    {
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[SessionAuthenticationHandler.SchemeName] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description = "Session token from POST /auth/dev-login.",
            };
            document.Components.SecuritySchemes[GameServerAuthenticationHandler.SchemeName] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = GameServerAuthenticationHandler.HeaderName,
                Description = "Game server key, one of the backend's GameServers:Keys. Never sent by game clients.",
            };
            return Task.CompletedTask;
        });

        options.AddOperationTransformer(async (operation, context, _) =>
        {
            var provider = context.ApplicationServices.GetRequiredService<IAuthorizationPolicyProvider>();
            var metadata = new EndpointMetadataCollection(context.Description.ActionDescriptor.EndpointMetadata);
            // One requirement per scheme: OpenAPI reads the list as "any one of these".
            foreach (var scheme in AuthPolicies.AcceptedSchemes(await AuthPolicies.EffectivePolicyAsync(provider, metadata)))
            {
                operation.Security ??= [];
                operation.Security.Add(new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(scheme, context.Document)] = [],
                });
            }
        });
    }
}
