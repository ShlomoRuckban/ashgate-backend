using System.Text.Json.Serialization;
using Ashgate.Backend.Accounts;
using Ashgate.Backend.Json;

namespace Ashgate.Backend.Characters;

[JsonConverter(typeof(ExactNameEnumConverter<CharacterClass>))]
public enum CharacterClass
{
    Warrior,
}

// Character names: 3 to 12 characters, ASCII letters, digits and '_', unique across all characters ignoring case.
public static class CharacterNames
{
    public const int MinLength = 3;
    public const int MaxLength = 12;

    public static string? Validate(string? name) => NameRules.Validate(name, MinLength, MaxLength);

    public static string Key(string name) => NameRules.Key(name);
}

// Invariants the database also enforces with check constraints.
public static class CharacterLimits
{
    public const int MinLevel = 1;
    public const int MaxLevel = 20;
    public const int ClassMaxLength = 32;
}

// Bound from the "Characters" section when first resolved, after the host is built, so test overrides apply.
public sealed class CharacterOptions
{
    public const string Section = "Characters";

    public int MaxPerAccount { get; set; } = 4;
}
