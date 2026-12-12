using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Ashgate.Backend.Tests;

public sealed class RoleMigrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Accounts_created_before_roles_become_Players()
    {
        await using var factory = new BackendFactory(postgres.ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("Accounts");
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO \"Accounts\" (\"Id\", \"Name\", \"NameKey\", \"CreatedAt\") VALUES ({Guid.NewGuid()}, 'OldTimer', 'oldtimer', now())");

        await migrator.MigrateAsync();

        // Raw text, because EF reads an unknown role string as Player too.
        var stored = await db.Database
            .SqlQuery<string>($"SELECT \"Role\" AS \"Value\" FROM \"Accounts\" WHERE \"NameKey\" = 'oldtimer'")
            .SingleAsync();
        Assert.Equal(nameof(AccountRole.Player), stored);
    }
}
