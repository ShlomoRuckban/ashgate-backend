using Ashgate.Backend.Characters;

namespace Ashgate.Backend.Data;

public sealed class Character
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public Account Account { get; set; } = null!;

    // As the player typed it.
    public required string Name { get; set; }

    // Lowercased Name. Its unique index makes names unique across all characters, ignoring case.
    public required string NameKey { get; set; }

    public CharacterClass Class { get; set; }

    // The game's chosen branch; null before the choice. Needs level 10 or more (a check constraint).
    public AdvancedBranch? AdvancedClass { get; set; }

    // Skillbar slots 1 to 9 at indexes 0 to 8; null is an empty slot.
    public string?[] Skillbar { get; set; } = new string?[SkillLimits.SlotCount];

    public int Level { get; set; }

    public long Xp { get; set; }

    public long Currency { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    // The game's enhancement generator state (LootRngState); all four null when none is stored.
    public ulong? EnhancementRng0 { get; set; }

    public ulong? EnhancementRng1 { get; set; }

    public ulong? EnhancementRng2 { get; set; }

    public ulong? EnhancementRng3 { get; set; }

    // PostgreSQL's xmin system column, a concurrency token: it changes with every update of the row.
    public uint Version { get; set; }
}
