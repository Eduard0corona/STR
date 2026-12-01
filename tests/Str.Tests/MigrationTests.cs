using Microsoft.EntityFrameworkCore;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

public sealed class MigrationTests
{
    [Fact]
    public void Model_has_no_changes_without_a_migration()
    {
        // No se conecta a ninguna base: compara el modelo de EF con la última migración.
        using var db = new StrDbContext(new DbContextOptionsBuilder<StrDbContext>().UseNpgsql("Host=localhost").Options);

        Assert.False(db.Database.HasPendingModelChanges(),
            "El modelo cambió y falta su migración (ver «Migraciones» en el README).");
    }
}

[Collection(PostgresCollection.Name)]
public sealed class MigratedDatabaseTests(PostgresFixture pg)
{
    [Fact]
    public async Task Test_database_is_built_by_the_migrations()
    {
        await using var db = pg.CreateContext();

        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}
