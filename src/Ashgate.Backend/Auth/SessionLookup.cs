using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Ashgate.Backend.Auth;

public sealed record LiveSession(Guid SessionId, Guid AccountId, string Name, AccountRole Role, AccountBan? Ban)
{
    public bool IsBanned(DateTimeOffset now) => Ban?.IsActive(now) ?? false;
}

// The one place that decides whether a session token is good, for players' requests and for game servers' session checks.
public static class SessionLookup
{
    // Null for an unknown, expired or revoked session. A banned account's session is returned: callers check IsBanned.
    public static Task<LiveSession?> FindAsync(AshgateDbContext db, byte[] tokenHash, DateTimeOffset now, CancellationToken ct) =>
        db.Sessions
            .AsNoTracking()
            .Where(s => s.TokenHash == tokenHash && s.RevokedAt == null && s.ExpiresAt > now)
            // A left join, so the index finds this account's open ban; FirstOrDefault here would read every open ban.
            .SelectMany(
                s => db.AccountBans.Where(b => b.AccountId == s.AccountId && b.ClosedAt == null).DefaultIfEmpty(),
                (s, ban) => new LiveSession(s.Id, s.AccountId, s.Account.Name, s.Account.Role, ban))
            .FirstOrDefaultAsync(ct);
}
