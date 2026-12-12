namespace Ashgate.Backend.Accounts;

// Account names: 3 to 16 characters, ASCII letters, digits and '_', unique ignoring case.
public static class AccountNames
{
    public const int MinLength = 3;
    public const int MaxLength = 16;

    public static string? Validate(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length < MinLength || name.Length > MaxLength)
        {
            return $"Name must be {MinLength} to {MaxLength} characters long.";
        }
        foreach (var c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '_')
            {
                return "Name may only contain letters (A-Z, a-z), digits and '_'.";
            }
        }
        return null;
    }

    public static string Key(string name) => name.ToLowerInvariant();
}
