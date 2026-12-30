namespace Ashgate.Backend.Data;

// An account's latest ban. Banning again replaces it, unbanning deletes it, and one whose end has passed no longer counts.
public sealed class AccountBan
{
    public const int ReasonMaxLength = 200;

    public Guid AccountId { get; set; }

    // Null for a ban without an end.
    public DateTimeOffset? Until { get; set; }

    public string? Reason { get; set; }

    // Not a foreign key: a foreign key check would lock the banner's row and could deadlock with a role change.
    public Guid BannedByAccountId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public bool IsActive(DateTimeOffset now) => Until is null || Until > now;
}
