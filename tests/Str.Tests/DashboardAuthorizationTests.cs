using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Str.Api;
using Str.Api.Security;
using Str.Api.Status;
using Str.Application.Abstractions;
using Str.Application.Traceability;
using Str.Domain.Traceability;
using Str.Infrastructure;
using Str.Infrastructure.Persistence;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>
/// Qué puede hacer cada rol en el dashboard (tabla de permisos del diseño de seguridad), con los endpoints reales de
/// la API. La liberación queda a nombre de quien inició sesión, ya no de lo que mande el cuerpo.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class DashboardAuthorizationTests(PostgresFixture pg) : IAsyncLifetime
{
    private DashboardEndpointsHost _host = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _host = await DashboardEndpointsHost.StartAsync(pg, configure: s => AddDashboardServices(s, pg),
            map: Endpoints.MapStrEndpoints);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    /// <summary>Lo que registra Program.cs para los endpoints del dashboard, sin los workers.</summary>
    internal static void AddDashboardServices(IServiceCollection s, PostgresFixture pg)
    {
        s.AddInfrastructure(pg.ConnectionString);
        s.RemoveAll<IHostedService>();
        var time = TimeProvider.System;
        s.AddSingleton(new NotificationProbe()).AddScoped<IRealtimeNotifier, ProbeNotifier>()
            .AddSingleton<ISizerGateway>(new FakeSizerGateway()).AddSingleton(new TraceabilityOptions())
            .AddScoped<TraceabilityService>()
            .AddSingleton(new SizerConnectionStatus(time)).AddSingleton(new PlcConnectionStatus(time))
            .AddSingleton(InMemoryRejectedRequestLog.Plc(time)).AddSingleton(new PlcOptions())
            .AddSingleton(new BackupOptions()).AddSingleton(new BackupMonitor(new BackupOptions()))
            .AddSingleton(new CertificateMonitor(null))
            .AddScoped<SizerEventIngestor>().AddScoped<PlcEventIngestor>().AddScoped<PlcReception>()
            .AddScoped<SystemStatus>().AddScoped<DiagnosticReport>().AddScoped<SizerEventsQuery>();
        s.Configure<SizerOptions>(_ => { }).Configure<PlcOptions>(_ => { });
        s.AddSignalR();
    }

    private async Task<HttpResponseMessage> SendAs(string? role, string method, string url)
    {
        var client = role is null ? _host.NewClient() : await _host.SignedInAs("u-" + Guid.NewGuid().ToString("N")[..8], role);
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST") request.Content = JsonContent.Create(new { code = "L-NUEVO" });
        return await client.SendAsync(request);
    }

    [Theory]
    [InlineData("GET", "/api/overview", null, 401)]
    [InlineData("GET", "/api/overview", Roles.Duenos, 200)]
    [InlineData("POST", "/api/lots", Roles.Operador, 403)]
    [InlineData("POST", "/api/lots", Roles.Supervisor, 200)]
    [InlineData("GET", "/api/trace/lot?code=X", Roles.Operador, 403)]
    [InlineData("GET", "/api/trace/lot?code=X", Roles.Calidad, 404)]
    [InlineData("GET", "/api/status", Roles.Supervisor, 403)]
    [InlineData("GET", "/api/status", Roles.Soporte, 200)]
    [InlineData("GET", "/api/diagnostics", Roles.Supervisor, 403)]
    [InlineData("GET", "/api/diagnostics", Roles.Soporte, 200)]
    [InlineData("GET", "/api/sizer-events", Roles.Calidad, 403)]
    [InlineData("GET", "/api/summary/day?from=2026-12-30T07:00:00Z&to=2026-12-31T07:00:00Z", null, 401)]
    [InlineData("GET", "/api/summary/day?from=2026-12-30T07:00:00Z&to=2026-12-31T07:00:00Z", Roles.Operador, 403)]
    [InlineData("GET", "/api/summary/day?from=2026-12-30T07:00:00Z&to=2026-12-31T07:00:00Z", Roles.Admin, 403)]
    [InlineData("GET", "/api/summary/day?from=2026-12-30T07:00:00Z&to=2026-12-31T07:00:00Z", Roles.Duenos, 200)]
    [InlineData("GET", "/api/summary/day", Roles.Duenos, 400)]
    [InlineData("GET", "/api/summary/day?from=2026-12-31T07:00:00Z&to=2026-12-30T07:00:00Z", Roles.Duenos, 400)]
    [InlineData("GET", "/api/summary/day?from=2026-01-01T07:00:00Z&to=2026-12-31T07:00:00Z", Roles.Duenos, 400)]
    // El tope de 25 horas en su límite: el día en que cambia el horario dura eso y tiene que poder verse.
    [InlineData("GET", "/api/summary/day?from=2026-12-30T07:00:00Z&to=2026-12-31T08:00:00Z", Roles.Duenos, 200)]
    [InlineData("GET", "/api/summary/day?from=2026-12-30T07:00:00Z&to=2026-12-31T08:00:01Z", Roles.Duenos, 400)]
    [InlineData("GET", "/api/summary/day?from=2026-12-30T07:00:00Z&to=2026-12-30T07:00:00Z", Roles.Duenos, 400)]
    [InlineData("DELETE", "/api/plc/heartbeats?station=a", Roles.Supervisor, 403)]
    [InlineData("DELETE", "/api/plc/heartbeats?station=a", Roles.Admin, 404)]
    [InlineData("GET", "/integrations/plc/v1/reception/reads/a/b", null, 404)]
    [InlineData("GET", "/health", null, 200)]
    public async Task Each_endpoint_answers_by_role(string method, string url, string? role, int expected) =>
        Assert.Equal(expected, (int)(await SendAs(role, method, url)).StatusCode);

    [Theory]
    [InlineData("log", false, 1)]
    [InlineData("sap", true, 0)]
    public async Task The_summary_does_not_say_the_erp_is_connected_when_it_only_writes_to_the_log(
        string destination, bool connected, int sent)
    {
        // Con «log», un bin «enviado» solo quedó escrito en el log: contarlo como si estuviera en el ERP sería falso (E10).
        await using var host = await DashboardEndpointsHost.StartAsync(pg, map: Endpoints.MapStrEndpoints, configure: s =>
        {
            AddDashboardServices(s, pg);
            s.AddSingleton(new TraceabilityOptions { ErpDestination = destination });
        });
        var owner = await host.SignedInAs("rosa", Roles.Duenos);
        // Un bin cuyo envío solo se escribió en el log. Con otro destino configurado no está en ese ERP.
        await using (var db = pg.CreateContext())
        {
            var at = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
            var bin = new OutboundBin
            {
                Station = "salida", BinCode = "BIN-1", OutletId = 1, NetWeightKg = 381m, ReadAt = at,
                Pack = new Pack { SizerBatchGuid = "g", SizerPackId = 1, OutletId = 1, SizerWeightKg = 380m, ReceivedAt = at },
            };
            db.OutboundBins.Add(bin);
            db.Outbox.Add(new OutboxMessage
            {
                Destination = "log", IdempotencyKey = ErpMessages.KeyFor(bin.PublicId), MessageType = "outbound-bin", Payload = "{}",
                CreatedAt = at, ProcessedAt = at,
            });
            await db.SaveChangesAsync();
        }

        var summary = await owner.GetFromJsonAsync<JsonElement>("/api/summary/day?from=2026-12-30T07:00:00Z&to=2026-12-31T07:00:00Z");

        Assert.Equal(connected, summary.GetProperty("erpConnected").GetBoolean());
        Assert.Equal((1, sent),
            (summary.GetProperty("day").GetProperty("outboundBins").GetInt32(), summary.GetProperty("day").GetProperty("sentToErp").GetInt32()));
    }

    [Fact]
    public void Every_integration_endpoint_answers_without_a_session()
    {
        // El PLC y el Sizer no inician sesión: un endpoint de /integrations sin AllowAnonymous les contestaría 401, que no
        // reenvían, y el evento se perdería. Recorre todos, también los que se agreguen después.
        var routes = _host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/integrations", StringComparison.Ordinal) == true)
            .ToList();

        Assert.True(routes.Count >= 8, $"Solo se encontraron {routes.Count} endpoints de /integrations.");
        Assert.All(routes, e => Assert.True(e.Metadata.GetMetadata<IAllowAnonymous>() is not null,
            $"{e.DisplayName} pide sesión: el PLC o el Sizer recibirían 401."));
    }

    [Theory]
    [InlineData("/integrations/plc/v1/reception/decisions")]
    [InlineData("/integrations/plc/v1/outbound-bins")]
    [InlineData("/integrations/plc/v1/reception/reads")]
    [InlineData("/integrations/plc/v1/reception/weights")]
    public async Task The_plc_gets_to_its_endpoints_without_session_or_dashboard_headers(string url)
    {
        // Como el PLC: sin cookie y sin X-STR-Request, que el cliente del dashboard sí agrega.
        using var plc = new HttpClient(_host.Server.CreateHandler()) { BaseAddress = new Uri("https://localhost/") };

        var response = await plc.PostAsync(url, JsonContent.Create(new { }));
        var body = await response.Content.ReadAsStringAsync();

        // Llega al endpoint, que rechaza el cuerpo vacío con su propio mensaje: no es el 401 de la sesión ni el 400 del
        // filtro contra CSRF.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(AuthSetup.RequestHeader, body);
    }

    [Fact]
    public async Task A_valid_plc_reading_is_accepted_without_session_or_dashboard_headers()
    {
        using var plc = new HttpClient(_host.Server.CreateHandler()) { BaseAddress = new Uri("https://localhost/") };

        var response = await plc.PostAsJsonAsync("/integrations/plc/v1/reception/reads",
            new { requestId = 1, station = "recepcion-1", lotCode = "L-1", occurredAt = "2026-12-22T08:00:00-07:00" });

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Accepted });
    }

    [Fact]
    public async Task A_failed_lot_registration_leaves_no_audit_entry()
    {
        var client = await _host.SignedInAs("ana", Roles.Supervisor);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/lots", new { code = " " })).StatusCode);

        await using var db = pg.CreateContext();
        Assert.False(await db.AuditLog.AnyAsync(a => a.Action == "lot-registered"));
    }

    [Fact]
    public async Task The_old_review_endpoints_are_gone()
    {
        // Un bin en revisión se libera o se rechaza con el botón del panel de Rochin (ADR 0023), no desde el dashboard.
        var client = await _host.SignedInAs("ana", Roles.Supervisor);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/inbound-bins/1/release", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/inbound-bins/1/reject", null)).StatusCode);
    }

    [Fact]
    public async Task Registering_a_lot_is_audited()
    {
        var client = await _host.SignedInAs("ana", Roles.Supervisor);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/lots", new { code = "L-77" })).StatusCode);

        await using var db = pg.CreateContext();
        var entry = await db.AuditLog.SingleAsync(a => a.Action == "lot-registered");
        Assert.Equal("ana", entry.UserName);
        Assert.Equal("L-77", entry.Target);
    }

    [Fact]
    public async Task Registering_an_existing_lot_again_is_not_audited_twice()
    {
        var ana = await _host.SignedInAs("ana", Roles.Supervisor);
        var luis = await _host.SignedInAs("luis", Roles.Supervisor);

        Assert.Equal(HttpStatusCode.OK, (await ana.PostAsJsonAsync("/api/lots", new { code = "L-77" })).StatusCode);
        // Otra vez, por otra persona y con espacios: el lote ya existe y no cambia nada.
        Assert.Equal(HttpStatusCode.OK, (await luis.PostAsJsonAsync("/api/lots", new { code = " L-77 " })).StatusCode);

        await using var db = pg.CreateContext();
        var entry = await db.AuditLog.SingleAsync(a => a.Action == "lot-registered");
        Assert.Equal(("ana", "L-77"), (entry.UserName, entry.Target));
    }

    [Fact]
    public async Task Registering_a_lot_says_whether_it_was_created_and_its_state()
    {
        var ana = await _host.SignedInAs("ana", Roles.Supervisor);
        await using (var db = pg.CreateContext())
        {
            var closed = new Lot("L-VIEJO", DateTimeOffset.UtcNow.AddDays(-9));
            closed.Activate(null, DateTimeOffset.UtcNow.AddDays(-9));
            closed.Close(DateTimeOffset.UtcNow.AddDays(-8));
            db.Lots.Add(closed);
            await db.SaveChangesAsync();
        }

        var created = await (await ana.PostAsJsonAsync("/api/lots", new { code = "L-NUEVO" })).Content.ReadFromJsonAsync<JsonElement>();
        var again = await (await ana.PostAsJsonAsync("/api/lots", new { code = "L-NUEVO" })).Content.ReadFromJsonAsync<JsonElement>();
        // Un lote cerrado hace días, fuera de los 20 del overview: el panel tiene que saber que no cambió y que está cerrado.
        var old = await (await ana.PostAsJsonAsync("/api/lots", new { code = "L-VIEJO" })).Content.ReadFromJsonAsync<JsonElement>();

        Assert.True(created.GetProperty("created").GetBoolean());
        Assert.False(again.GetProperty("created").GetBoolean());
        Assert.False(old.GetProperty("created").GetBoolean());
        Assert.Equal("L-VIEJO", old.GetProperty("code").GetString());
        // Como texto: el panel compara con "Closed" (RegisterLot.tsx). Con el estado como número, el aviso diría en verde
        // que no cambió nada.
        Assert.Equal("Closed", old.GetProperty("status").GetString());
        Assert.Equal("Pending", created.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("L-1\nL-2")]
    [InlineData("L-1\tX")]
    public async Task A_lot_code_that_is_empty_or_has_control_characters_is_400(string code)
    {
        var ana = await _host.SignedInAs("ana", Roles.Supervisor);

        var response = await ana.PostAsJsonAsync("/api/lots", new { code });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.False(await db.Lots.AnyAsync());
        Assert.False(await db.AuditLog.AnyAsync(a => a.Action == "lot-registered"));
    }

    [Fact]
    public async Task A_lot_code_longer_than_the_column_is_400_and_not_500()
    {
        var ana = await _host.SignedInAs("ana", Roles.Supervisor);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await ana.PostAsJsonAsync("/api/lots", new { code = new string('L', Lot.MaxCodeLength + 1) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await ana.PostAsJsonAsync("/api/lots", new { code = new string('L', Lot.MaxCodeLength) })).StatusCode);
    }

    [Fact]
    public async Task A_lot_and_its_audit_entry_are_saved_together()
    {
        var ana = await _host.SignedInAs("ana", Roles.Supervisor);
        var luis = await _host.SignedInAs("luis", Roles.Supervisor);

        // Dos registros del mismo lote nuevo a la vez: los dos lo ven nuevo y anotan, y el UNIQUE de lots.code hace fallar
        // al segundo. Su entrada de bitácora tiene que caer con él; si se guardara aparte, quedarían dos responsables. Y el
        // segundo no es un error: contesta como un registro repetido, no 500.
        for (var round = 0; round < 8; round++)
        {
            var code = $"L-CARRERA-{round}";
            async Task<JsonElement> Register(HttpClient client)
            {
                var response = await client.PostAsJsonAsync("/api/lots", new { code });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return await response.Content.ReadFromJsonAsync<JsonElement>();
            }
            var replies = await Task.WhenAll(Register(ana), Register(luis));

            Assert.Equal(1, replies.Count(r => r.GetProperty("created").GetBoolean()));
            Assert.All(replies, r => Assert.Equal("Pending", r.GetProperty("status").GetString()));
            await using var db = pg.CreateContext();
            Assert.Equal(1, await db.Lots.CountAsync(l => l.Code == code));
            Assert.Equal(1, await db.AuditLog.CountAsync(a => a.Action == "lot-registered" && a.Target == code));
        }
    }

    [Fact]
    public async Task The_hub_refuses_without_a_session()
    {
        var response = await _host.NewClient().PostAsync("/hubs/monitor/negotiate?negotiateVersion=1", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_hub_accepts_a_signed_in_user()
    {
        var client = await _host.SignedInAs("ana", Roles.Operador);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/hubs/monitor/negotiate?negotiateVersion=1", null)).StatusCode);
    }

    [Fact]
    public async Task A_post_without_the_request_header_is_400()
    {
        var client = await _host.SignedInAs("ana", Roles.Supervisor);

        // Como un formulario de otro sitio: lleva la cookie de la sesión y ningún header propio.
        var absent = new HttpRequestMessage(HttpMethod.Post, "/api/lots") { Content = JsonContent.Create(new { code = "L-1" }) };
        absent.Options.Set(DashboardEndpointsHost.WithoutRequestHeader, true);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(absent)).StatusCode);

        // Con otro valor que no sea "1", tampoco.
        var wrong = new HttpRequestMessage(HttpMethod.Post, "/api/lots") { Content = JsonContent.Create(new { code = "L-1" }) };
        wrong.Headers.Add(AuthSetup.RequestHeader, "0");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(wrong)).StatusCode);

        await using var db = pg.CreateContext();
        Assert.False(await db.Lots.AnyAsync(l => l.Code == "L-1"));
    }
}
