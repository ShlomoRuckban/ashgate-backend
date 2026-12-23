namespace Ashgate.Backend.Data;

// One learned skill of a character: the game's LearnedSkill record (skill id, rank, chosen modifier ids).
public sealed class CharacterSkill
{
    public Guid CharacterId { get; set; }

    public required string SkillId { get; set; }

    public int Rank { get; set; }

    // In the order the game sent them.
    public List<string> Modifiers { get; set; } = [];
}
