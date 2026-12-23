using Npgsql;

namespace Ashgate.Backend.Tests;

// Creates a throwaway database for one test class and drops it afterwards, also when tests fail.
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string AdminConnectionVariable = "ASHGATE_TEST_ADMIN_CONNECTION";
    // Locally the password comes from PostgreSQL's pgpass file (see CLAUDE.md); CI sets the variable.
    private const string DefaultAdminConnection = "Host=localhost;Port=5432;Username=postgres;Database=postgres";

    private readonly string _adminConnection;
    private readonly string _databaseName = $"ashgate_test_{Guid.NewGuid():N}";

    public PostgresFixture()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(AdminConnectionVariable);
        _adminConnection = string.IsNullOrWhiteSpace(fromEnvironment) ? DefaultAdminConnection : fromEnvironment;
        ConnectionString = new NpgsqlConnectionStringBuilder(_adminConnection) { Database = _databaseName }.ConnectionString;
    }

    public string ConnectionString { get; }

    public async Task InitializeAsync()
    {
        try
        {
            await ExecuteAdminAsync($"CREATE DATABASE \"{_databaseName}\"");
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"Test PostgreSQL is not reachable with {AdminConnectionVariable} or the local default (see CLAUDE.md): {e.Message}", e);
        }
    }

    public async Task DisposeAsync()
    {
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            NpgsqlConnection.ClearPool(connection);
        }
        await ExecuteAdminAsync($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)");
    }

    private async Task ExecuteAdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_adminConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
