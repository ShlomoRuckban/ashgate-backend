using Microsoft.EntityFrameworkCore;

namespace Ashgate.Backend.Data;

// One ban of an account. Rows are never deleted, so an account's rows are its ban history; at most one of them is open.
public sealed class AccountBan
{
    public const int ReasonMaxLength = 200;

    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    // Null for a ban without an end.
    public DateTimeOffset? Until { get; set; }

    public string? Reason { get; set; }

    // Neither account id below is a foreign key: its check would lock that account's row and could deadlock with a role change.
    public Guid BannedByAccountId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    // When it was lifted or replaced by a newer ban, and by whom. Both stay null on a ban that ran out, until a newer one replaces it.
    public DateTimeOffset? ClosedAt { get; set; }

    public Guid? ClosedByAccountId { get; set; }

    public bool IsActive(DateTimeOffset now) => ClosedAt is null && (Until is null || Until > now);

    // The account's open ban, or null. It may have run out: check IsActive.
    public static Task<AccountBan?> FindOpenAsync(AshgateDbContext db, Guid accountId, CancellationToken ct) =>
        db.AccountBans.SingleOrDefaultAsync(b => b.AccountId == accountId && b.ClosedAt == null, ct);
}
