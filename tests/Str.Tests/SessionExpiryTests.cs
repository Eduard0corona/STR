using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Time.Testing;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>
/// El vencimiento de la sesión de punta a punta, con la cookie real y el reloj de prueba: lo que conecta
/// SessionRules con cada request (AuthSetup.ValidateSessionAsync). SessionRulesTests prueba solo la regla.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class SessionExpiryTests(PostgresFixture pg) : IAsyncLifetime
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private DashboardEndpointsHost _host = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _host = await DashboardEndpointsHost.StartAsync(pg, _time, map: app =>
        {
            UserAdminEndpoints.Map(app);
            app.MapGet("/api/probe", () => "ok").RequireAuthorization(Policies.ViewOperation);
            // Como el hub de SignalR: bajo /hubs, y sin X-STR-Background, que el navegador no manda en el WebSocket.
            app.MapGet("/hubs/probe", () => "ok").RequireAuthorization(Policies.ViewOperation);
        });
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static Task<HttpResponseMessage> Probe(HttpClient client, bool background = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/probe");
        if (background) request.Headers.Add(SessionRules.BackgroundHeader, "1");
        return client.SendAsync(request);
    }

    [Fact]
    public async Task A_session_ends_after_30_minutes_without_use()
    {
        var luis = await _host.SignedInAs("luis", Roles.Operador);

        _time.Advance(TimeSpan.FromMinutes(31));

        Assert.Equal(HttpStatusCode.Unauthorized, (await Probe(luis)).StatusCode);
    }

    [Fact]
    public async Task Using_the_dashboard_keeps_the_session_open()
    {
        var luis = await _host.SignedInAs("luis", Roles.Operador);

        // Cada consulta del operador renueva la última actividad: 40 minutos en uso no la cierran.
        for (var i = 0; i < 4; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(10));
            Assert.Equal(HttpStatusCode.OK, (await Probe(luis)).StatusCode);
        }
    }

    [Fact]
    public async Task Background_refreshes_do_not_keep_the_session_open()
    {
        var luis = await _host.SignedInAs("luis", Roles.Operador);

        // Una pestaña abierta que solo refresca sola no cuenta como uso: los refrescos de los minutos 10 y 20 no renuevan
        // la sesión, así que a los 31 minutos ya se cerró. Si renovaran, a los 31 seguiría abierta.
        for (var i = 0; i < 2; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(10));
            Assert.Equal(HttpStatusCode.OK, (await Probe(luis, background: true)).StatusCode);
        }
        _time.Advance(TimeSpan.FromMinutes(11));

        Assert.Equal(HttpStatusCode.Unauthorized, (await Probe(luis, background: true)).StatusCode);
    }

    [Fact]
    public async Task After_a_role_change_the_session_keeps_working_and_keeps_its_times()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        var luis = await _host.SignedInAs("luis", Roles.Operador);
        var id = (await admin.GetFromJsonAsync<JsonElement[]>("/api/admin/users"))!
            .Single(u => u.GetProperty("userName").GetString() == "luis").GetProperty("id").GetInt64();
        // 20 minutos sin uso antes del cambio: si al rehacer la identidad los tiempos volvieran a empezar, la sesión
        // duraría 30 minutos más desde aquí.
        _time.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsJsonAsync($"/api/admin/users/{id}/roles", new { roles = new[] { Roles.Calidad } })).StatusCode);

        // El primer request rehace la identidad con los roles nuevos; el segundo tiene que seguir leyendo los tiempos. Son
        // de fondo para no renovar la última actividad.
        Assert.Equal(HttpStatusCode.OK, (await Probe(luis, background: true)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Probe(luis, background: true)).StatusCode);

        // 31 minutos desde el último uso real: con los tiempos conservados se cerró; si hubieran vuelto a empezar, no.
        _time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Probe(luis, background: true)).StatusCode);
    }

    [Fact]
    public async Task The_realtime_hub_does_not_keep_the_session_open()
    {
        var luis = await _host.SignedInAs("luis", Roles.Operador);

        // El WebSocket de SignalR llega sin X-STR-Background: una reconexión a los 20 minutos no debe contar como uso.
        _time.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(HttpStatusCode.OK, (await luis.GetAsync("/hubs/probe")).StatusCode);

        _time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Probe(luis)).StatusCode);
    }
}
