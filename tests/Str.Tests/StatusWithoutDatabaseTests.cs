using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Str.Api;
using Str.Api.Security;
using Str.Api.Status;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

/// <summary>
/// Con la base caída, el estado y el diagnóstico siguen contestando a quien ya tenía sesión: es como Soporte ve la base
/// en rojo. La revisión de la sesión consulta al usuario en la base, y antes eso daba 500 justo en esta falla.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StatusWithoutDatabaseTests(PostgresFixture pg) : IAsyncLifetime
{
    private readonly DatabaseSwitch _database = new();
    private DashboardEndpointsHost _host = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _host = await DashboardEndpointsHost.StartAsync(pg, configure: s =>
        {
            DashboardAuthorizationTests.AddDashboardServices(s, pg);
            // Toda conexión nueva a PostgreSQL falla mientras el interruptor esté abajo, como con la base detenida.
            s.ConfigureDbContext<StrDbContext>(o => o.AddInterceptors(_database));
        }, map: app =>
        {
            Endpoints.MapStrEndpoints(app);
            // No toca la base: si falla con la base abajo, es porque la revisión de la sesión la necesita.
            app.MapGet("/api/probe-sin-base", () => "ok").RequireAuthorization(Policies.ViewOperation);
        });
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task With_the_database_down_status_answers_with_the_database_in_red()
    {
        var soporte = await _host.SignedInAs("sofia", Roles.Soporte);

        _database.Down = true;
        var response = await soporte.GetAsync("/api/status");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var components = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("components");
        var database = components.EnumerateArray().Single(c => c.GetProperty("key").GetString() == "database");
        // Como Program.cs (AddStrJson): el estado va como texto, que es lo que lee el dashboard.
        Assert.Equal(nameof(HealthState.Bad), database.GetProperty("state").GetString());
    }

    [Fact]
    public async Task With_the_database_down_the_diagnostics_still_arrive()
    {
        var soporte = await _host.SignedInAs("sofia", Roles.Soporte);

        _database.Down = true;

        Assert.Equal(HttpStatusCode.OK, (await soporte.GetAsync("/api/diagnostics")).StatusCode);
    }

    [Fact]
    public async Task With_the_database_down_other_endpoints_still_fail()
    {
        var soporte = await _host.SignedInAs("sofia", Roles.Soporte);

        _database.Down = true;

        // Solo el estado y el diagnóstico pasan con la cookie; lo demás sigue necesitando revisar al usuario, y falla,
        // aunque el endpoint mismo no use la base (como el hub). Si cualquier cookie valiera sin base, también la de un
        // usuario desactivado entraría. El host de prueba no tiene manejador de errores: la falla llega como excepción.
        var failed = false;
        try { failed = !(await soporte.GetAsync("/api/probe-sin-base")).IsSuccessStatusCode; }
        catch (InvalidOperationException) { failed = true; }
        Assert.True(failed);
    }

    private sealed class DatabaseSwitch : DbConnectionInterceptor
    {
        public volatile bool Down;

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken ct = default) =>
            Down ? throw new InvalidOperationException("La base no responde (prueba).") : ValueTask.FromResult(result);

        public override InterceptionResult ConnectionOpening(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
            Down ? throw new InvalidOperationException("La base no responde (prueba).") : result;
    }

    [Fact]
    public async Task With_the_database_down_a_health_screen_still_shows_the_database_in_red()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        var created = await admin.PostAsJsonAsync("/api/admin/devices", new { name = "Mantenimiento", views = new[] { "salud" } });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/devices/{id}/register-this", null)).StatusCode);
        // Ya es la pantalla y no el administrador, que también ve la salud y tiene su propio camino sin base.
        var me = await admin.GetFromJsonAsync<JsonElement>("/auth/me");
        Assert.Equal(id, me.GetProperty("device").GetProperty("id").GetInt64());

        _database.Down = true;
        var response = await admin.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var components = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("components");
        var database = components.EnumerateArray().Single(c => c.GetProperty("key").GetString() == "database");
        Assert.Equal(nameof(HealthState.Bad), database.GetProperty("state").GetString());
    }

}
