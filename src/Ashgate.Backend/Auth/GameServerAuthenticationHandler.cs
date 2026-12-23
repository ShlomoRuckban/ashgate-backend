using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Ashgate.Backend.Auth;

// Game servers: "X-Game-Server-Key: <key>", one of GameServers:Keys. Only endpoints whose policy names this scheme run it,
// so the key is never read on player-only endpoints, and it is never looked up as a session token.
public sealed class GameServerAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptionsMonitor<GameServerOptions> servers,
    GameServerKeyErrorLog errorLog)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "GameServer";
    public const string HeaderName = "X-Game-Server-Key";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var values))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }
        string[] keys;
        try
        {
            keys = servers.CurrentValue.UsableKeys().ToArray();
        }
        catch (OptionsValidationException e)
        {
            // A reloaded settings file with a bad key: refuse every server until it's fixed. The message names the setting, never a key.
            if (errorLog.ShouldLog())
            {
                Logger.LogError("{Section} is invalid, so every game server key is refused: {Failure}", GameServerOptions.Section, e.Message);
            }
            return Task.FromResult(AuthenticateResult.Fail("Game server keys are misconfigured."));
        }
        if (values.Count != 1 || string.IsNullOrEmpty(values[0]) || !IsKnownKey(values[0]!, keys))
        {
            return Task.FromResult(AuthenticateResult.Fail("Unknown game server key."));
        }

        var identity = new ClaimsIdentity([new Claim(AuthPolicies.CallerClaim, AuthPolicies.GameServerCaller)], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }

    // Compares SHA-256 hashes in constant time against every key, so neither the match nor the key lengths show in the timing.
    public static bool IsKnownKey(string candidate, IEnumerable<string> keys)
    {
        var candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        var found = false;
        foreach (var key in keys)
        {
            found |= CryptographicOperations.FixedTimeEquals(candidateHash, SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        }
        return found;
    }
}
