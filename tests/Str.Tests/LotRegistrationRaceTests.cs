using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Str.Api;
using Str.Api.Security;
using Str.Domain.Traceability;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

/// <summary>
/// El choque de dos registros del mismo lote, forzado sin depender del tiempo: otro supervisor guarda el lote justo
/// después de que este request lo buscó y no lo encontró, y antes de su SaveChanges.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class LotRegistrationRaceTests(PostgresFixture pg) : IAsyncLifetime
{
    private DashboardEndpointsHost _host = null!;
    private SomeoneElseRegistersFirst _race = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _race = new SomeoneElseRegistersFirst(pg);
        _host = await DashboardEndpointsHost.StartAsync(pg, configure: s =>
        {
            DashboardAuthorizationTests.AddDashboardServices(s, pg);
            s.ConfigureDbContext<StrDbContext>(o => o.AddInterceptors(_race));
        }, map: Endpoints.MapStrEndpoints);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Losing_the_race_answers_like_a_repeated_registration_and_not_500()
    {
        var ana = await _host.SignedInAs("ana", Roles.Supervisor);

        var response = await ana.PostAsJsonAsync("/api/lots", new { code = "L-CHOQUE" });

        Assert.True(_race.Raced, "La prueba tenía que forzar el choque con el UNIQUE de lots.code.");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reply = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(reply.GetProperty("created").GetBoolean());
        Assert.Equal("L-CHOQUE", reply.GetProperty("code").GetString());
        Assert.Equal("Pending", reply.GetProperty("status").GetString());
        await using var db = pg.CreateContext();
        Assert.Equal(1, await db.Lots.CountAsync(l => l.Code == "L-CHOQUE"));
        // El lote lo registró el otro: la entrada de bitácora de ana cayó con su transacción.
        Assert.False(await db.AuditLog.AnyAsync(a => a.Action == "lot-registered" && a.UserName == "ana"));
    }

    /// <summary>Antes del primer SaveChanges que agrega un lote, lo guarda por otra conexión, como otro supervisor.</summary>
    private sealed class SomeoneElseRegistersFirst(PostgresFixture pg) : SaveChangesInterceptor
    {
        public bool Raced { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            var added = eventData.Context?.ChangeTracker.Entries<Lot>().FirstOrDefault(e => e.State == EntityState.Added);
            if (!Raced && added is not null)
            {
                Raced = true;
                await using var other = pg.CreateContext();
                other.Lots.Add(new Lot(added.Entity.Code, DateTimeOffset.UtcNow));
                await other.SaveChangesAsync(ct);
            }
            return result;
        }
    }
}
