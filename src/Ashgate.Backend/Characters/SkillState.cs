using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Ashgate.Backend.Characters;

// Basic invariants of a character's skill state. The tree rules (points, level gates, prerequisites, sections,
// milestones) need the game's data, so game servers check them.
public static partial class SkillLimits
{
    // The game's Skillbar.SlotCount.
    public const int SlotCount = 9;

    // The game's SkillData.RankCap.
    public const int MaxRank = 10;

    public const int IdMaxLength = 64;

    // Bounds the stored rows per character; the Warrior has 13 skills in the game today.
    public const int MaxSkills = 64;

    // The game's SkillData.IdPattern: dot-separated lowercase parts, none of them like "r2" or "h1".
    [GeneratedRegex(@"^(?![rh]\d+(\.|$))[a-z0-9_]+(\.(?![rh]\d+(\.|$))[a-z0-9_]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SkillIdPattern();

    // The game's SkillData.ModifierIdPattern.
    [GeneratedRegex(@"^(?![rh]\d+$)[a-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ModifierIdPattern();

    public static bool IsSkillId(string? id) => id is { Length: > 0 and <= IdMaxLength } && SkillIdPattern().IsMatch(id);

    public static bool IsModifierId(string? id) => id is { Length: > 0 and <= IdMaxLength } && ModifierIdPattern().IsMatch(id);

    // Error messages keyed by field, empty when the state passes. The level rule needs the stored level, so the endpoint checks it.
    public static Dictionary<string, string[]> Validate(SkillStateRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Skills is null)
        {
            errors["skills"] = ["Expected an array of learned skills."];
        }
        else if (request.Skills.Length > MaxSkills)
        {
            errors["skills"] = [$"At most {MaxSkills} learned skills."];
        }
        else
        {
            ValidateSkills(request.Skills, errors);
        }

        if (request.Skillbar is null)
        {
            errors["skillbar"] = ["Expected an array of filled slots."];
        }
        else if (request.Skillbar.Length > SlotCount)
        {
            errors["skillbar"] = [$"At most {SlotCount} filled slots."];
        }
        else
        {
            ValidateSkillbar(request.Skillbar, request.Skills, errors);
        }
        return errors;
    }

    private static void ValidateSkills(LearnedSkillState[] skills, Dictionary<string, string[]> errors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < skills.Length; i++)
        {
            var key = $"skills[{i}]";
            if (skills[i] is not { } skill)
            {
                errors[key] = ["Expected a learned skill object."];
                continue;
            }
            if (!IsSkillId(skill.SkillId))
            {
                errors[$"{key}.skillId"] = [$"Not a skill id: lowercase dot-separated parts of a-z, 0-9 and '_', at most {IdMaxLength} characters."];
            }
            else if (!seen.Add(skill.SkillId))
            {
                errors[$"{key}.skillId"] = [$"'{skill.SkillId}' is listed more than once."];
            }
            if (skill.Rank is < 1 or > MaxRank)
            {
                errors[$"{key}.rank"] = [$"Rank must be 1 to {MaxRank}."];
            }
            ValidateModifiers(skill, key, errors);
        }
    }

    private static void ValidateModifiers(LearnedSkillState skill, string key, Dictionary<string, string[]> errors)
    {
        if (skill.Modifiers is null)
        {
            errors[$"{key}.modifiers"] = ["Expected an array of modifier ids."];
            return;
        }
        // The game's milestones sit at ranks 2 and up, one pick each, and a pick needs its rank reached.
        if (skill.Modifiers.Length > Math.Clamp(skill.Rank, 1, MaxRank) - 1)
        {
            errors[$"{key}.modifiers"] = ["At most rank - 1 modifiers: one pick per reached milestone, and milestones start at rank 2."];
            return;
        }
        if (skill.Modifiers.Any(m => !IsModifierId(m)))
        {
            errors[$"{key}.modifiers"] = [$"Not a modifier id: a-z, 0-9 and '_', at most {IdMaxLength} characters."];
        }
        else if (skill.Modifiers.Distinct(StringComparer.Ordinal).Count() != skill.Modifiers.Length)
        {
            errors[$"{key}.modifiers"] = ["A modifier is listed more than once."];
        }
    }

    private static void ValidateSkillbar(SkillbarSlot[] skillbar, LearnedSkillState[]? skills, Dictionary<string, string[]> errors)
    {
        var learned = (skills ?? []).Where(s => s?.SkillId is not null).Select(s => s.SkillId).ToHashSet(StringComparer.Ordinal);
        var slots = new HashSet<int>();
        var slotted = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < skillbar.Length; i++)
        {
            var key = $"skillbar[{i}]";
            if (skillbar[i] is not { } entry)
            {
                errors[key] = ["Expected a slot object."];
                continue;
            }
            if (entry.Slot is < 1 or > SlotCount)
            {
                errors[$"{key}.slot"] = [$"Slot must be 1 to {SlotCount}."];
            }
            else if (!slots.Add(entry.Slot))
            {
                errors[$"{key}.slot"] = [$"Slot {entry.Slot} is listed more than once."];
            }
            if (entry.SkillId is null || !learned.Contains(entry.SkillId))
            {
                errors[$"{key}.skillId"] = [$"'{entry.SkillId}' isn't in the learned skills."];
            }
            else if (!slotted.Add(entry.SkillId))
            {
                errors[$"{key}.skillId"] = [$"'{entry.SkillId}' is in more than one slot."];
            }
        }
    }
}

// The game's LearnedSkill: modifiers are the chosen milestone picks, in the order they were picked.
public sealed record LearnedSkillState(
    [property: JsonRequired] string SkillId,
    [property: JsonRequired] int Rank,
    [property: JsonRequired] string[] Modifiers);

// A filled skillbar slot: slot 1 to 9 is key 1 to 9. A slot that isn't listed is empty.
public sealed record SkillbarSlot([property: JsonRequired] int Slot, [property: JsonRequired] string SkillId);

// The whole skill state of a character, written at once. Every field is required; advancedClass may be null.
public sealed record SkillStateRequest(
    [property: JsonRequired] AdvancedBranch? AdvancedClass,
    [property: JsonRequired] LearnedSkillState[] Skills,
    [property: JsonRequired] SkillbarSlot[] Skillbar,
    [property: JsonRequired] uint Version);

// Skills are ordered by skill id and slots by slot. Version is the character's, shared with progress writes.
public sealed record SkillStateResponse(AdvancedBranch? AdvancedClass, LearnedSkillState[] Skills, SkillbarSlot[] Skillbar, uint Version);
