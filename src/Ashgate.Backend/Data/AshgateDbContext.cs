using Ashgate.Backend.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Ashgate.Backend.Data;

public sealed class AshgateDbContext(DbContextOptions<AshgateDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<Session> Sessions => Set<Session>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(account =>
        {
            account.Property(a => a.Name).HasMaxLength(AccountNames.MaxLength);
            account.Property(a => a.NameKey).HasMaxLength(AccountNames.MaxLength);
            account.HasIndex(a => a.NameKey).IsUnique();
            account.Property(a => a.Role).HasConversion<string>().HasMaxLength(16);
        });

        modelBuilder.Entity<Session>(session =>
        {
            session.HasIndex(s => s.TokenHash).IsUnique();
            session.HasOne(s => s.Account).WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
