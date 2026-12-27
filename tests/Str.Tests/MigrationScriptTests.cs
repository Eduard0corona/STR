using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

/// <summary>
/// En planta el esquema no se aplica con MigrateAsync, como aquí y en desarrollo, sino con el script idempotente que arma
/// deploy/publish.sh (dotnet ef migrations script --idempotent) y que corren la primera instalación y update.sh. Ese
/// script envuelve cada sentencia de una migración en un bloque PL/pgSQL, donde, por ejemplo, un SELECT suelto falla:
/// una migración puede pasar todas las demás pruebas y aun así dejar a STR sin arrancar en planta.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class MigrationScriptTests(PostgresFixture pg)
{
    private static string Script(StrDbContext db, string? to = null) =>
        db.GetService<IMigrator>().GenerateScript(fromMigration: null, toMigration: to, MigrationsSqlGenerationOptions.Idempotent);

    private async Task<string> NewDatabaseAsync()
    {
        var name = "script_" + Guid.NewGuid().ToString("N")[..12];
        await using var admin = new NpgsqlConnection(pg.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin)) await create.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(pg.ConnectionString) { Database = name }.ConnectionString;
    }

    private static async Task RunAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static StrDbContext Context(string connectionString) =>
        new(new DbContextOptionsBuilder<StrDbContext>().UseNpgsql(connectionString).Options);

    [Fact]
    public async Task The_plant_script_builds_an_empty_database_and_running_it_again_changes_nothing()
    {
        var connectionString = await NewDatabaseAsync();
        await using var db = Context(connectionString);
        var script = Script(db);

        await RunAsync(connectionString, script);
        await RunAsync(connectionString, script);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(db.Database.GetMigrations().Count(), (await db.Database.GetAppliedMigrationsAsync()).Count());
    }

    [Fact]
    public async Task The_plant_script_numbers_the_lots_already_activated_when_it_adds_the_activation_order()
    {
        // Una planta que actualiza desde una versión anterior a AddLotActivationOrder ya tiene lotes activados.
        var connectionString = await NewDatabaseAsync();
        await using var db = Context(connectionString);
        await RunAsync(connectionString, Script(db, "20261223071233_AddDevices"));
        await RunAsync(connectionString, """
            INSERT INTO lots (code, status, created_at, activated_at) VALUES
              ('L-B', 'Active', now(), '2026-12-20T10:00:00Z'),
              ('L-A', 'Closed', now(), '2026-12-20T08:00:00Z'),
              ('L-P', 'Pending', now(), NULL);
            """);

        await RunAsync(connectionString, Script(db));

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var read = new NpgsqlCommand("SELECT string_agg(code || '=' || coalesce(activation_order::text, '-'), ',' ORDER BY code) FROM lots", connection);
        Assert.Equal("L-A=1,L-B=2,L-P=-", await read.ExecuteScalarAsync());
        await using var next = new NpgsqlCommand("SELECT nextval('lot_activation_order')", connection);
        Assert.Equal(3L, await next.ExecuteScalarAsync());
    }
}
