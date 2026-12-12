namespace Ashgate.Backend.Auth;

// Bound from the "GameServers" section and read on every request, so test overrides and key changes in the local settings file apply.
public sealed class GameServerOptions
{
    public const string Section = "GameServers";
    public const int MinKeyLength = 32;

    // One key per game server. Missing or empty accepts no server; blank entries are ignored.
    public string?[] Keys { get; set; } = [];

    public IEnumerable<string> UsableKeys() => (Keys ?? []).OfType<string>().Where(k => !string.IsNullOrWhiteSpace(k));
}
