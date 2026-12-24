using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Str.Api;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>
/// El Simulador de la línea por HTTPS con sesión (plan de seguridad, tarea 20): solo soporte y administrador, solo con
/// el interruptor encendido, por el inbox como la estación «simulador», y anotado en la bitácora.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class SimulatorEndpointsTests(PostgresFixture pg) : IAsyncLifetime
{
    private DashboardEndpointsHost _host = null!;
    private int _users;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        await Start(enabled: true);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private async Task Start(bool enabled)
    {
        _host = await DashboardEndpointsHost.StartAsync(pg, configure: s =>
        {
            DashboardAuthorizationTests.AddDashboardServices(s, pg);
            s.Configure<SimulatorOptions>(o => o.Enabled = enabled);
        }, map: Endpoints.MapStrEndpoints);
    }

    private Task<HttpClient> As(string role) => _host.SignedInAs($"sim{++_users}", role);

    private static object Read(string requestId, string station = "estacion-real") =>
        new { requestId, station, lotCode = "L-NO-REGISTRADO", occurredAt = DateTimeOffset.UtcNow };

    [Fact]
    public async Task With_the_switch_off_the_simulator_is_404_even_for_admin()
    {
        await _host.DisposeAsync();
        await Start(enabled: false);
        var admin = await As(Roles.Admin);

        var response = await admin.PostAsJsonAsync("/api/sim/plc/v1/reception/reads", Read("1"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/auth/me")).GetProperty("simulatorEnabled").GetBoolean());
        await using var db = pg.CreateContext();
        Assert.Empty(await db.Inbox.ToListAsync());
    }

    [Theory]
    [InlineData(Roles.Supervisor)]
    [InlineData(Roles.Operador)]
    public async Task Only_support_and_admin_can_use_it(string role)
    {
        var client = await As(role);

        var response = await client.PostAsJsonAsync("/api/sim/plc/v1/reception/reads", Read("1"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Without_a_session_it_is_401()
    {
        var response = await _host.NewClient().PostAsJsonAsync("/api/sim/plc/v1/reception/reads", Read("1"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_simulated_read_goes_through_the_inbox_as_station_simulador_whatever_the_body_says()
    {
        var support = await As(Roles.Soporte);

        var response = await support.PostAsJsonAsync("/api/sim/plc/v1/reception/reads", Read("41"));

        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted, response.StatusCode.ToString());
        await using var db = pg.CreateContext();
        var message = Assert.Single(await db.Inbox.ToListAsync());
        // El Simulador no se hace pasar por una estación real: la estación la pone el servidor.
        Assert.Equal("v1:simulador:41", message.MessageKey);
        var status = await support.GetFromJsonAsync<JsonElement>("/api/sim/plc/v1/reception/reads/41");
        Assert.Equal("41", status.GetProperty("requestId").GetString());
    }

    [Theory]
    [InlineData("{\"requestId\":\"51\",\"station\":\"x\",\"Station\":\"rochin-1\",\"lotCode\":\"L\",\"occurredAt\":\"2026-12-23T10:00:00Z\"}", true)]
    [InlineData("{\"RequestId\":\"51\",\"STATION\":\"rochin-1\",\"lotCode\":\"L\",\"occurredAt\":\"2026-12-23T10:00:00Z\"}", true)]
    [InlineData("{\"requestId\":\"51\",\"station\":\"x\",\"station\":\"rochin-1\",\"lotCode\":\"L\",\"occurredAt\":\"2026-12-23T10:00:00Z\"}", false)]
    [InlineData("[1,2]", false)]
    public async Task No_spelling_of_station_in_the_body_reaches_a_real_station(string body, bool accepted)
    {
        var support = await As(Roles.Soporte);

        var response = await support.PostAsync("/api/sim/plc/v1/reception/reads",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        await using var db = pg.CreateContext();
        var keys = await db.Inbox.Select(m => m.MessageKey).ToListAsync();
        Assert.DoesNotContain(keys, k => k.Contains("rochin"));
        if (accepted)
        {
            Assert.Equal("v1:simulador:51", Assert.Single(keys));
            // El requestId se lee igual que lo lee el contrato v1, sin distinguir mayúsculas.
            Assert.True(await db.AuditLog.AnyAsync(a => a.Action == "simulator-step" && a.Target == "simulador:51"));
        }
        else
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(keys);
        }
    }

    [Fact]
    public async Task A_weight_and_a_decision_go_as_station_simulador_whatever_the_body_says()
    {
        var support = await As(Roles.Soporte);

        var weight = await support.PostAsJsonAsync("/api/sim/plc/v1/reception/weights",
            new { requestId = "61", station = "rochin-1", readRequestId = "60", netWeightKg = 400.5m, occurredAt = DateTimeOffset.UtcNow });
        var decision = await support.PostAsJsonAsync("/api/sim/plc/v1/reception/decisions",
            new { requestId = "62", station = "rochin-1", readRequestId = "60", decision = "released", occurredAt = DateTimeOffset.UtcNow });

        Assert.Equal(HttpStatusCode.OK, weight.StatusCode);
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
        await using var db = pg.CreateContext();
        var keys = await db.Inbox.Select(m => m.MessageKey).OrderBy(k => k).ToListAsync();
        Assert.Equal(2, keys.Count);
        // La recepción: el peso busca su lectura en la misma estación que la lectura del Simulador.
        Assert.All(keys, k => Assert.StartsWith("v1:simulador:", k));
        Assert.Contains(keys, k => k.StartsWith("v1:simulador:61"));
        Assert.Contains(keys, k => k.StartsWith("v1:simulador:62"));
    }

    [Fact]
    public async Task An_outbound_bin_goes_as_station_simulador_salida()
    {
        var admin = await As(Roles.Admin);

        var response = await admin.PostAsJsonAsync("/api/sim/plc/v1/outbound-bins",
            new { requestId = "7", station = "otra", outletId = 3, binCode = "BS-1", occurredAt = DateTimeOffset.UtcNow });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.StartsWith("v1:simulador-salida:7", Assert.Single(await db.Inbox.ToListAsync()).MessageKey);
    }

    [Theory]
    [InlineData(Roles.Soporte)]
    [InlineData(Roles.Admin)]
    public async Task Step_0_registers_the_lot_for_support_and_admin_with_its_audit_entry(string role)
    {
        var client = await As(role);

        var response = await client.PostAsJsonAsync("/api/sim/lots", new { code = "L-SIM-0" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("created").GetBoolean());
        await using var db = pg.CreateContext();
        Assert.True(await db.Lots.AnyAsync(l => l.Code == "L-SIM-0"));
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == "lot-registered" && a.Target == "L-SIM-0" && a.UserName == "sim1"));
        // Operación sigue pidiendo Supervisor: el paso 0 no abre /api/lots.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/lots", new { code = "L-SIM-1" })).StatusCode);
    }

    [Fact]
    public async Task Step_0_follows_the_switch_and_the_roles()
    {
        var supervisor = await As(Roles.Supervisor);
        Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.PostAsJsonAsync("/api/sim/lots", new { code = "L-X" })).StatusCode);

        await _host.DisposeAsync();
        await Start(enabled: false);
        var admin = await As(Roles.Admin);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync("/api/sim/lots", new { code = "L-X" })).StatusCode);
        await using var db = pg.CreateContext();
        Assert.Empty(await db.Lots.ToListAsync());
    }

    [Fact]
    public async Task Each_step_is_audited_with_who_did_it()
    {
        var support = await As(Roles.Soporte);

        await support.PostAsJsonAsync("/api/sim/plc/v1/reception/reads", Read("9"));
        await support.PostAsJsonAsync("/api/sim/plc/v1/reception/reads", new { nada = 1 });

        await using var db = pg.CreateContext();
        var steps = await db.AuditLog.Where(a => a.Action == "simulator-step").OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(2, steps.Count);
        Assert.All(steps, s => Assert.Equal("sim1", s.UserName));
        Assert.Equal("simulador:9", steps[0].Target);
        Assert.Equal("400", steps[1].Result);
    }

    [Fact]
    public async Task While_on_the_technical_view_and_the_health_screens_show_it_red()
    {
        var support = await As(Roles.Soporte);

        var status = await support.GetFromJsonAsync<JsonElement>("/api/status");

        var simulator = status.GetProperty("components").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "simulator");
        Assert.Equal("Bad", simulator.GetProperty("state").GetString());
        // Lo que leen las pantallas de salud de la planta: solo nombre y color, y el Simulador entre ellos.
        var health = await support.GetFromJsonAsync<JsonElement>("/api/health");
        var onScreen = health.GetProperty("components").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "simulator");
        Assert.Equal("Bad", onScreen.GetProperty("state").GetString());
        Assert.True((await support.GetFromJsonAsync<JsonElement>("/auth/me")).GetProperty("simulatorEnabled").GetBoolean());
    }

    [Fact]
    public async Task While_off_there_is_no_simulator_component()
    {
        await _host.DisposeAsync();
        await Start(enabled: false);
        var support = await As(Roles.Soporte);

        var status = await support.GetFromJsonAsync<JsonElement>("/api/status");

        Assert.DoesNotContain(status.GetProperty("components").EnumerateArray(), c => c.GetProperty("key").GetString() == "simulator");
    }
}
