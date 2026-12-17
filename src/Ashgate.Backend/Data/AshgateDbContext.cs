using Ashgate.Backend.Accounts;
using Ashgate.Backend.Characters;
using Microsoft.EntityFrameworkCore;

namespace Ashgate.Backend.Data;

public sealed class AshgateDbContext(DbContextOptions<AshgateDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<Character> Characters => Set<Character>();

    public DbSet<CharacterSkill> CharacterSkills => Set<CharacterSkill>();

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

        modelBuilder.Entity<Character>(character =>
        {
            character.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Characters_Level", $"\"Level\" BETWEEN {CharacterLimits.MinLevel} AND {CharacterLimits.MaxLevel}");
                t.HasCheckConstraint("CK_Characters_Xp", "\"Xp\" >= 0");
                t.HasCheckConstraint("CK_Characters_Currency", "\"Currency\" >= 0");
                var branches = string.Join(", ", Enum.GetNames<AdvancedBranch>().Select(n => $"'{n}'"));
                t.HasCheckConstraint("CK_Characters_AdvancedClass",
                    $"\"AdvancedClass\" IS NULL OR (\"AdvancedClass\" IN ({branches}) AND \"Level\" >= {CharacterLimits.AdvancedClassLevel})");
                t.HasCheckConstraint("CK_Characters_Skillbar", $"cardinality(\"Skillbar\") = {SkillLimits.SlotCount}");
            });
            character.Property(c => c.Name).HasMaxLength(CharacterNames.MaxLength);
            character.Property(c => c.NameKey).HasMaxLength(CharacterNames.MaxLength);
            character.HasIndex(c => c.NameKey).IsUnique();
            character.Property(c => c.Class).HasConversion<string>().HasMaxLength(CharacterLimits.ClassMaxLength);
            character.Property(c => c.AdvancedClass).HasConversion<string>().HasMaxLength(CharacterLimits.ClassMaxLength);
            character.Property(c => c.Skillbar).HasDefaultValueSql($"array_fill(NULL::text, ARRAY[{SkillLimits.SlotCount}])");
            character.HasOne(c => c.Account).WithMany().HasForeignKey(c => c.AccountId).OnDelete(DeleteBehavior.Cascade);
            character.Property(c => c.Version).IsRowVersion();
        });

        modelBuilder.Entity<CharacterSkill>(skill =>
        {
            skill.ToTable(t => t.HasCheckConstraint("CK_CharacterSkills_Rank", $"\"Rank\" BETWEEN 1 AND {SkillLimits.MaxRank}"));
            skill.HasKey(s => new { s.CharacterId, s.SkillId });
            skill.Property(s => s.SkillId).HasMaxLength(SkillLimits.IdMaxLength);
            skill.HasOne<Character>().WithMany().HasForeignKey(s => s.CharacterId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
