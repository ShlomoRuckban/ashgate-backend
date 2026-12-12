namespace Ashgate.Backend.Accounts;

// Account names: 3 to 16 characters, ASCII letters, digits and '_', unique ignoring case.
public static class AccountNames
{
    public const int MinLength = 3;
    public const int MaxLength = 16;

    public static string? Validate(string? name) => NameRules.Validate(name, MinLength, MaxLength);

    public static string Key(string name) => NameRules.Key(name);
}
