using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Str.Infrastructure.Identity;
using Str.Api;
using Str.Api.Hubs;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>
/// Las pantallas registradas de la planta (ADR 0024): Operación o la salud sin que nadie inicie sesión, nada más, y fuera
/// en cuanto se revocan.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class DeviceTests(PostgresFixture pg) : IAsyncLifetime
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private DashboardEndpointsHost _host = null!;
    private int _admins;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _host = await DashboardEndpointsHost.StartAsync(pg, _time, configure: s => DashboardAuthorizationTests.AddDashboardServices(s, pg),
            map: Endpoints.MapStrEndpoints);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static async Task<long> CreateDevice(HttpClient admin, string name, params string[] views)
    {
        var response = await admin.PostAsJsonAsync("/api/admin/devices", new { name, views });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
    }

    /// <summary>Un administrador en el navegador de esa PC: da de alta la pantalla y la registra ahí.</summary>
    private async Task<(HttpClient Screen, long Id)> RegisteredScreen(string name, params string[] views)
    {
        var client = await _host.SignedInAs($"jefe{++_admins}", Roles.Admin);
        var id = await CreateDevice(client, name, views);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/admin/devices/{id}/register-this", null)).StatusCode);
        return (client, id);
    }

    [Fact]
    public async Task Registering_this_browser_swaps_the_admin_session_for_the_screen()
    {
        var (screen, id) = await RegisteredScreen("Recepción 1", "operacion");

        var me = await screen.GetFromJsonAsync<JsonElement>("/auth/me");
        Assert.Equal("Recepción 1", me.GetProperty("device").GetProperty("name").GetString());
        Assert.Equal(id, me.GetProperty("device").GetProperty("id").GetInt64());
        Assert.Equal(0, me.GetProperty("roles").GetArrayLength());
        // Quien use la PC después ya no es administrador.
        Assert.Equal(HttpStatusCode.Forbidden, (await screen.GetAsync("/api/admin/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await screen.GetAsync("/api/overview")).StatusCode);
        await using var db = pg.CreateContext();
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == "device-registered" && a.Device == "Recepción 1"));
    }

    [Fact]
    public async Task An_operation_screen_sees_operation_and_nothing_else()
    {
        var (screen, _) = await RegisteredScreen("Línea", "operacion");

        Assert.Equal(HttpStatusCode.OK, (await screen.GetAsync("/api/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await screen.GetAsync("/api/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await screen.GetAsync("/api/trace/lot?code=L-1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await screen.GetAsync("/api/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await screen.PostAsJsonAsync("/api/lots", new { code = "L-1" })).StatusCode);
    }

    [Fact]
    public async Task A_health_screen_gets_the_colors_without_configuration()
    {
        var (screen, _) = await RegisteredScreen("Mantenimiento", "salud");

        var response = await screen.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var health = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(health.GetProperty("components").GetArrayLength() > 0);
        // Cada componente trae solo su nombre y su color: el mensaje lleva configuración y errores internos.
        foreach (var component in health.GetProperty("components").EnumerateArray())
            Assert.Equal(["key", "name", "state"], component.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.False(health.TryGetProperty("config", out _));
        Assert.False(health.TryGetProperty("downtime", out _));
        Assert.False(health.TryGetProperty("plcRejections", out _));
        Assert.Equal(HttpStatusCode.Forbidden, (await screen.GetAsync("/api/overview")).StatusCode);
    }

    [Fact]
    public async Task A_revoked_screen_is_out_on_its_next_request()
    {
        var (screen, id) = await RegisteredScreen("Empaque", "operacion");
        var admin = await _host.SignedInAs("otro-jefe", Roles.Admin);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/devices/{id}/revoke", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await screen.GetAsync("/api/overview")).StatusCode);
        // Quién la dio de alta y quién la revocó, en la bitácora.
        await using var db = pg.CreateContext();
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == "device-created" && a.Device == "Empaque" && a.UserName == "jefe1"));
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == "device-revoked" && a.Device == "Empaque" && a.UserName == "otro-jefe"));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/admin/devices/{id}/register-this", null)).StatusCode);
    }

    [Fact]
    public async Task Revoking_a_screen_closes_its_realtime_connections()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        var id = await CreateDevice(admin, "Pasillo", "operacion");
        await using var db = pg.CreateContext();
        var device = await db.Devices.SingleAsync(d => d.Id == id);
        var hubs = _host.Services.GetRequiredService<HubSessions>();
        // El identificador sale del principal de la pantalla, como lo arma SignalR con StrUserIdProvider: sin él, la
        // conexión no quedaría registrada y revocarla no la cerraría.
        // SignalR usa el IUserIdProvider registrado; con el de omisión, una pantalla no tendría identificador.
        Assert.IsType<StrUserIdProvider>(_host.Services.GetRequiredService<IUserIdProvider>());
        var screenId = StrUserIdProvider.UserIdOf(DeviceClaims.Principal(device, DateTimeOffset.UtcNow));
        Assert.Equal(StrUserIdProvider.DeviceKey(id), screenId);
        var screen = new FakeConnection(screenId!);
        var person = new FakeConnection("1");
        hubs.Add(screen);
        hubs.Add(person);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/devices/{id}/revoke", null)).StatusCode);

        Assert.True(screen.Aborted);
        Assert.False(person.Aborted);
    }

    [Fact]
    public async Task A_screen_does_not_close_for_idleness_but_does_after_30_days()
    {
        var (screen, _) = await RegisteredScreen("Andén", "operacion");

        _time.Advance(TimeSpan.FromHours(13));
        Assert.Equal(HttpStatusCode.OK, (await screen.GetAsync("/api/overview")).StatusCode);

        // Los dos lados del límite, contados desde el registro: un minuto antes de los 30 días sigue, a los 30 sale.
        _time.Advance(TimeSpan.FromDays(30) - TimeSpan.FromHours(13) - TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, (await screen.GetAsync("/api/overview")).StatusCode);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await screen.GetAsync("/api/overview")).StatusCode);
    }

    [Theory]
    [InlineData("", new[] { "operacion" }, HttpStatusCode.BadRequest)]
    [InlineData("Uno\nDos", new[] { "operacion" }, HttpStatusCode.BadRequest)]
    [InlineData("Recepción", new string[0], HttpStatusCode.BadRequest)]
    [InlineData("Recepción", new[] { "tecnico" }, HttpStatusCode.BadRequest)]
    [InlineData("Recepción", new[] { "operacion", "trazabilidad" }, HttpStatusCode.BadRequest)]
    public async Task A_screen_needs_a_name_and_only_operation_or_health(string name, string[] views, HttpStatusCode expected)
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);

        Assert.Equal(expected, (await admin.PostAsJsonAsync("/api/admin/devices", new { name, views })).StatusCode);
        await using var db = pg.CreateContext();
        Assert.False(await db.Devices.AnyAsync());
    }

    [Fact]
    public async Task Two_screens_cannot_share_a_name()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        await CreateDevice(admin, "Recepción 1", "operacion");

        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsJsonAsync("/api/admin/devices", new { name = " Recepción 1 ", views = new[] { "salud" } })).StatusCode);
    }

    [Fact]
    public async Task The_database_refuses_two_screens_with_the_same_name()
    {
        // La consulta previa del endpoint no basta con dos altas a la vez: el UNIQUE es la defensa, y el catch del
        // endpoint lo reconoce por este nombre de restricción para contestar 409 y no 500.
        await using var db = pg.CreateContext();
        db.Devices.Add(new Device("Recepción 1", ["operacion"], "jefe", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        await using var other = pg.CreateContext();
        other.Devices.Add(new Device("Recepción 1", ["salud"], "otro", DateTimeOffset.UtcNow));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => other.SaveChangesAsync());

        var pgEx = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, pgEx.SqlState);
        Assert.Equal("IX_devices_name", pgEx.ConstraintName);
    }

    [Fact]
    public async Task Only_an_admin_manages_screens()
    {
        var soporte = await _host.SignedInAs("sofia", Roles.Soporte);

        Assert.Equal(HttpStatusCode.Forbidden, (await soporte.GetAsync("/api/admin/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await soporte.PostAsJsonAsync("/api/admin/devices", new { name = "X", views = new[] { "operacion" } })).StatusCode);
    }

    private sealed class FakeConnection(string userIdentifier) : HubCallerContext
    {
        public bool Aborted { get; private set; }
        public override string ConnectionId { get; } = Guid.NewGuid().ToString("N");
        public override string? UserIdentifier { get; } = userIdentifier;
        public override System.Security.Claims.ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() => Aborted = true;
    }
}
