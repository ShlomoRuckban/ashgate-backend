namespace Ashgate.Backend.Data;

public sealed class Account
{
    public Guid Id { get; set; }

    // As the player typed it on first login.
    public required string Name { get; set; }

    // Lowercased Name. Its unique index makes names unique ignoring case.
    public required string NameKey { get; set; }

    public AccountRole Role { get; set; } = AccountRole.Player;

    public DateTimeOffset CreatedAt { get; set; }

    // Null unless loaded with Include. It may have ended: check IsActive.
    public AccountBan? Ban { get; set; }
}
