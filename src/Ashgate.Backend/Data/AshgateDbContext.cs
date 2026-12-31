using Ashgate.Backend.Accounts;
using Ashgate.Backend.Characters;
using Microsoft.EntityFrameworkCore;

namespace Ashgate.Backend.Data;

public sealed class AshgateDbContext(DbContextOptions<AshgateDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<AccountBan> AccountBans => Set<AccountBan>();

    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<Character> Characters => Set<Character>();

    public DbSet<CharacterSkill> CharacterSkills => Set<CharacterSkill>();

    public DbSet<CharacterItem> CharacterItems => Set<CharacterItem>();

    public DbSet<CharacterChestItem> CharacterChestItems => Set<CharacterChestItem>();

    public DbSet<ItemIdCounter> ItemIdCounters => Set<ItemIdCounter>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(account =>
        {
            account.Property(a => a.Name).HasMaxLength(AccountNames.MaxLength);
            account.Property(a => a.NameKey).HasMaxLength(AccountNames.MaxLength);
            account.HasIndex(a => a.NameKey).IsUnique();
            account.Property(a => a.Role).HasConversion<string>().HasMaxLength(16);
        });

        modelBuilder.Entity<AccountBan>(ban =>
        {
            // At most one open ban an account; every session lookup uses it too.
            ban.HasIndex(b => b.AccountId).IsUnique().HasFilter("\"ClosedAt\" IS NULL");
            ban.Property(b => b.Reason).HasMaxLength(AccountBan.ReasonMaxLength);
            ban.HasOne<Account>().WithMany().HasForeignKey(b => b.AccountId).OnDelete(DeleteBehavior.Cascade);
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
                // The game's LootRng.TryRestore needs at least two non-zero words.
                t.HasCheckConstraint("CK_Characters_EnhancementRng",
                    "num_nulls(\"EnhancementRng0\", \"EnhancementRng1\", \"EnhancementRng2\", \"EnhancementRng3\") = 4 OR ("
                    + "num_nulls(\"EnhancementRng0\", \"EnhancementRng1\", \"EnhancementRng2\", \"EnhancementRng3\") = 0 AND "
                    + "(\"EnhancementRng0\" <> 0)::int + (\"EnhancementRng1\" <> 0)::int + (\"EnhancementRng2\" <> 0)::int + (\"EnhancementRng3\" <> 0)::int >= 2)");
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

        var rarities = string.Join(", ", Enum.GetNames<Rarity>().Select(n => $"'{n}'"));
        modelBuilder.Entity<CharacterItem>(item =>
        {
            item.ToTable(t =>
            {
                t.HasCheckConstraint("CK_CharacterItems_ItemId", $"\"ItemId\" BETWEEN 1 AND {ItemLimits.MaxItemId}");
                t.HasCheckConstraint("CK_CharacterItems_Rarity", $"\"Rarity\" IN ({rarities})");
                t.HasCheckConstraint("CK_CharacterItems_Level", $"\"Level\" BETWEEN 0 AND {ItemLimits.MaxLevel}");
                t.HasCheckConstraint("CK_CharacterItems_Count", $"\"Count\" BETWEEN 1 AND {ItemLimits.MaxCount}");
                t.HasCheckConstraint("CK_CharacterItems_Place", "num_nonnulls(\"InventorySlot\", \"EquipmentSlot\", \"RuneSlot\") = 1");
                t.HasCheckConstraint("CK_CharacterItems_InventorySlot", $"\"InventorySlot\" BETWEEN 0 AND {ItemLimits.InventorySlots - 1}");
                t.HasCheckConstraint("CK_CharacterItems_EquipmentSlot", "\"EquipmentSlot\" IS NULL OR \"Count\" = 1");
                t.HasCheckConstraint("CK_CharacterItems_RuneSlot",
                    $"\"RuneSlot\" IS NULL OR (\"RuneSlot\" BETWEEN 0 AND {ItemLimits.RuneBoardSlots - 1} AND \"Count\" = 1 AND \"Level\" = 0)");
            });
            item.HasKey(i => new { i.CharacterId, i.ItemId });
            item.Property(i => i.DefinitionId).HasMaxLength(ItemLimits.IdMaxLength);
            item.Property(i => i.Rarity).HasConversion<string>().HasMaxLength(16);
            item.Property(i => i.EquipmentSlot).HasMaxLength(ItemLimits.EquipmentSlotMaxLength);
            item.HasIndex(i => new { i.CharacterId, i.InventorySlot }).IsUnique();
            item.HasIndex(i => new { i.CharacterId, i.EquipmentSlot }).IsUnique();
            item.HasIndex(i => new { i.CharacterId, i.RuneSlot }).IsUnique();
            // For the highest stored id (GET /items/next-id).
            item.HasIndex(i => i.ItemId);
            item.HasOne<Character>().WithMany().HasForeignKey(i => i.CharacterId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CharacterChestItem>(row =>
        {
            row.ToTable(t =>
            {
                t.HasCheckConstraint("CK_CharacterChestItems_Rarity", $"\"Rarity\" IN ({rarities})");
                t.HasCheckConstraint("CK_CharacterChestItems_Count", $"\"Count\" BETWEEN 1 AND {ItemLimits.MaxCount}");
                t.HasCheckConstraint("CK_CharacterChestItems_Chest", "\"Chest\" >= 0");
                t.HasCheckConstraint("CK_CharacterChestItems_Row", $"\"Row\" BETWEEN 0 AND {ItemLimits.MaxChestRows - 1}");
            });
            row.HasKey(r => new { r.CharacterId, r.Chest, r.Row });
            row.Property(r => r.DefinitionId).HasMaxLength(ItemLimits.IdMaxLength);
            row.Property(r => r.Rarity).HasConversion<string>().HasMaxLength(16);
            row.HasOne<Character>().WithMany().HasForeignKey(r => r.CharacterId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ItemIdCounter>(counter =>
        {
            counter.ToTable("ItemIdCounter", t =>
            {
                t.HasCheckConstraint("CK_ItemIdCounter_Id", $"\"Id\" = {ItemIdCounter.RowId}");
                t.HasCheckConstraint("CK_ItemIdCounter_Next", "\"Next\" >= 1");
            });
            counter.Property(c => c.Id).ValueGeneratedNever();
        });
    }
}
