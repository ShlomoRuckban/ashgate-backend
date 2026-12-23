using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ashgate.Backend.Tests;

public sealed class DatabaseTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Migrations_apply_and_the_database_reads_back_what_was_written()
    {
        await using var factory = new BackendFactory(postgres.ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();

        await db.Database.MigrateAsync();
        Assert.Contains(await db.Database.GetAppliedMigrationsAsync(), id => id.EndsWith("_Initial", StringComparison.Ordinal));

        await db.Database.ExecuteSqlRawAsync("CREATE TABLE probe (value integer NOT NULL); INSERT INTO probe VALUES (42);");
        var values = await db.Database.SqlQueryRaw<int>("SELECT value AS \"Value\" FROM probe").ToListAsync();
        Assert.Equal([42], values);
    }
}

public sealed class ConnectionStringTests
{
    [Fact]
    public async Task A_missing_connection_string_fails_with_a_clear_message_only_when_the_database_is_needed()
    {
        await using var factory = new BackendFactory(connectionString: null);
        var health = await factory.CreateClient().GetAsync("/health");
        health.EnsureSuccessStatusCode();

        await using var scope = factory.Services.CreateAsyncScope();
        var error = Assert.Throws<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Database.GetConnectionString());
        Assert.Contains("ConnectionStrings:Ashgate", error.Message);
    }
}
