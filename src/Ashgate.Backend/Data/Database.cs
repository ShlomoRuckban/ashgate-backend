namespace Ashgate.Backend.Data;

public static class Database
{
    public const string ConnectionStringName = "Ashgate";

    public static string GetConnectionString(IConfiguration configuration)
    {
        var value = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is missing. Set it in " +
                "appsettings.Development.local.json or the ConnectionStrings__Ashgate environment variable (see CLAUDE.md).");
        }
        return value;
    }
}
