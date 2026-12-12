namespace Ashgate.Backend.Auth;

// Bound from the "Auth" section when first resolved, after the host is built, so test overrides apply.
public sealed class AuthOptions
{
    public const string Section = "Auth";

    public DevLoginOptions DevLogin { get; set; } = new();

    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromDays(7);

    // Account names that become Admin when they log in. Only safe with dev login (docs/adr/0002-login.md).
    public string[] BootstrapAdmins { get; set; } = [];
}

public sealed class DevLoginOptions
{
    public bool Enabled { get; set; }
}
