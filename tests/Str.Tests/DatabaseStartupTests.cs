using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

[Collection(PostgresCollection.Name)]
public sealed class DatabaseStartupTests(PostgresFixture pg)
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static StrDbContext ContextFor(string connectionString) =>
        new(new DbContextOptionsBuilder<StrDbContext>().UseNpgsql(connectionString).Options);

    /// <summary>Una base nueva, sin tablas ni historial de migraciones, en el mismo servidor de pruebas.</summary>
    private async Task<StrDbContext> EmptyDatabase()
    {
        var name = "vacia_" + Guid.NewGuid().ToString("N")[..8];
        // Un nombre de base no puede ir como parámetro; este lo genera la prueba, no viene de afuera.
        var createDatabase = "CREATE DATABASE " + name;
        await using (var admin = pg.CreateContext())
            await admin.Database.ExecuteSqlRawAsync(createDatabase, Ct);
        return ContextFor(new NpgsqlConnectionStringBuilder(pg.ConnectionString) { Database = name }.ConnectionString);
    }

    private static Task<int> TableCount(StrDbContext db) =>
        db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'")
            .SingleAsync(Ct);

    [Fact]
    public async Task Outside_development_a_database_with_every_migration_starts()
    {
        await using var db = pg.CreateContext();

        var error = await Record.ExceptionAsync(() => DatabaseStartup.PrepareAsync(db, false, NullLogger.Instance, Ct));

        Assert.Null(error);
    }

    [Fact]
    public async Task Outside_development_missing_migrations_stop_the_start_and_change_nothing()
    {
        await using var db = await EmptyDatabase();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => DatabaseStartup.PrepareAsync(db, false, NullLogger.Instance, Ct));

        Assert.Contains("InitialCreate", error.Message);
        Assert.Equal(0, await TableCount(db));
    }

    [Fact]
    public async Task Outside_development_an_unreachable_database_does_not_stop_the_start()
    {
        // Puerto cerrado: la conexión se rechaza de inmediato.
        var unreachable = new NpgsqlConnectionStringBuilder(pg.ConnectionString) { Port = 1, Timeout = 3 }.ConnectionString;
        await using var db = ContextFor(unreachable);
        var log = new ListLogger();

        var error = await Record.ExceptionAsync(() => DatabaseStartup.PrepareAsync(db, false, log, Ct));

        Assert.Null(error);
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task In_development_missing_migrations_are_applied()
    {
        await using var db = await EmptyDatabase();

        await DatabaseStartup.PrepareAsync(db, true, NullLogger.Instance, Ct);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
        Assert.True(await TableCount(db) > 0);
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }
}
