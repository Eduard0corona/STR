using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Str.Infrastructure.Audit;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

/// <summary>
/// La bitácora: quién hizo qué. Una liberación y su entrada se guardan juntas o ninguna; lo que no es parte de un
/// evento (un inicio de sesión fallido) se guarda solo. Y nada desde STR puede cambiarla o borrarla.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AuditLogTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 15, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _time = new(Now);
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _services = new ServiceCollection().AddDbContext<StrDbContext>(o => o.UseNpgsql(pg.ConnectionString)).BuildServiceProvider();
    }

    public async Task DisposeAsync() => await _services.DisposeAsync();

    private AuditLog Log(StrDbContext db) => new(db, _services.GetRequiredService<IServiceScopeFactory>(), _time);

    [Fact]
    public async Task Add_is_saved_with_the_caller_transaction()
    {
        await using (var db = pg.CreateContext())
        {
            Log(db).Add(new AuditEvent(AuditActions.LotRegistered, "ok", UserName: "ana", Target: "L-7"));
            // Sin SaveChanges: si el registro del lote falla, su entrada tampoco queda.
        }
        await using (var db = pg.CreateContext())
            Assert.Equal(0, await db.AuditLog.CountAsync());

        await using (var db = pg.CreateContext())
        {
            Log(db).Add(new AuditEvent(AuditActions.LotRegistered, "ok", UserName: "ana", Target: "L-7"));
            await db.SaveChangesAsync();
        }
        await using (var db = pg.CreateContext())
        {
            var entry = await db.AuditLog.SingleAsync();
            Assert.Equal("lot-registered", entry.Action);
            Assert.Equal("ana", entry.UserName);
            Assert.Equal("L-7", entry.Target);
            Assert.Equal(Now, entry.At);
        }
    }

    [Fact]
    public async Task RecordNow_is_saved_on_its_own()
    {
        await using (var db = pg.CreateContext())
        {
            // Un cambio pendiente del request no se guarda con la entrada.
            db.Lots.Add(new Str.Domain.Traceability.Lot("L-NO-GUARDAR", Now));
            await Log(db).RecordNowAsync(new AuditEvent(AuditActions.LoginFailed, "fail", UserName: "luis", Ip: "10.0.0.9"), default);
        }
        await using (var db = pg.CreateContext())
        {
            var entry = await db.AuditLog.SingleAsync();
            Assert.Equal("login-failed", entry.Action);
            Assert.Equal("10.0.0.9", entry.Ip);
            Assert.Equal(Now, entry.At);
            Assert.Equal(0, await db.Lots.CountAsync());
        }
    }

    [Fact]
    public async Task The_log_cannot_be_updated_or_deleted()
    {
        await using var db = pg.CreateContext();
        await Log(db).RecordNowAsync(new AuditEvent(AuditActions.Login, "ok", UserName: "ana"), default);

        var update = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE audit_log SET user_name = 'otro'"));
        Assert.Contains("audit_log solo admite inserciones", update.MessageText);
        var delete = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("DELETE FROM audit_log"));
        Assert.Contains("audit_log solo admite inserciones", delete.MessageText);
    }

    [Fact]
    public async Task Identity_tables_exist_after_migrating()
    {
        await using var db = pg.CreateContext();
        var tables = await db.Database
            .SqlQueryRaw<string>("SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'")
            .ToListAsync();

        Assert.Contains("users", tables);
        Assert.Contains("roles", tables);
        Assert.Contains("user_roles", tables);
        Assert.Contains("audit_log", tables);
    }
}
