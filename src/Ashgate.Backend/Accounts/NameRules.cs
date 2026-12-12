namespace Ashgate.Backend.Accounts;

// Shared by account and character names: ASCII letters, digits and '_', compared ignoring case through a lowercased key.
public static class NameRules
{
    public static string? Validate(string? name, int minLength, int maxLength)
    {
        if (string.IsNullOrEmpty(name) || name.Length < minLength || name.Length > maxLength)
        {
            return $"Name must be {minLength} to {maxLength} characters long.";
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
