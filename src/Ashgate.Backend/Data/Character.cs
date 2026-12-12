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

    // Chosen at level 10; stays null until the skill tree task writes it.
    public string? AdvancedClass { get; set; }

    public int Level { get; set; }

    public long Xp { get; set; }

    public long Currency { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    // PostgreSQL's xmin system column, a concurrency token: it changes with every update of the row.
    public uint Version { get; set; }
}
