using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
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

    private async Task<long> BinInReviewAsync()
    {
        await using var db = pg.CreateContext();
        var bin = InboundBin.NeedsReview("recepcion-1", "L-X", "Lote no registrado", DateTimeOffset.UtcNow);
        db.InboundBins.Add(bin);
        await db.SaveChangesAsync();
        return bin.Id;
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
    [InlineData("POST", "/api/inbound-bins/999/release", Roles.Duenos, 403)]
    [InlineData("POST", "/api/inbound-bins/999/release", Roles.Operador, 404)]
    [InlineData("POST", "/api/lots", Roles.Operador, 403)]
    [InlineData("POST", "/api/lots", Roles.Supervisor, 200)]
    [InlineData("GET", "/api/trace/lot?code=X", Roles.Operador, 403)]
    [InlineData("GET", "/api/trace/lot?code=X", Roles.Calidad, 404)]
    [InlineData("GET", "/api/status", Roles.Supervisor, 403)]
    [InlineData("GET", "/api/status", Roles.Soporte, 200)]
    [InlineData("GET", "/api/diagnostics", Roles.Supervisor, 403)]
    [InlineData("GET", "/api/diagnostics", Roles.Soporte, 200)]
    [InlineData("GET", "/api/sizer-events", Roles.Calidad, 403)]
    [InlineData("DELETE", "/api/plc/heartbeats?station=a", Roles.Supervisor, 403)]
    [InlineData("DELETE", "/api/plc/heartbeats?station=a", Roles.Admin, 404)]
    [InlineData("GET", "/integrations/plc/v1/reception/reads/a/b", null, 404)]
    [InlineData("GET", "/health", null, 200)]
    public async Task Each_endpoint_answers_by_role(string method, string url, string? role, int expected) =>
        Assert.Equal(expected, (int)(await SendAs(role, method, url)).StatusCode);

    [Fact]
    public async Task The_release_is_recorded_with_the_signed_in_user()
    {
        var id = await BinInReviewAsync();
        var client = await _host.SignedInAs("ana", Roles.Supervisor);

        // Lo que mande el cuerpo ya no cuenta: el nombre sale de la sesión.
        var response = await client.PostAsJsonAsync($"/api/inbound-bins/{id}/release", new { user = "otro" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.Equal("ana", (await db.InboundBins.SingleAsync(b => b.Id == id)).ReviewedBy);
        var entry = await db.AuditLog.SingleAsync(a => a.Action == "bin-released");
        Assert.Equal("ana", entry.UserName);
        Assert.Equal($"bin {id}", entry.Target);
    }

    [Fact]
    public async Task A_failed_release_leaves_no_audit_entry()
    {
        var client = await _host.SignedInAs("ana", Roles.Supervisor);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/inbound-bins/999/release", null)).StatusCode);

        await using var db = pg.CreateContext();
        Assert.False(await db.AuditLog.AnyAsync(a => a.Action == "bin-released"));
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
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/lots") { Content = JsonContent.Create(new { code = "L-1" }) };
        request.Headers.Add(AuthSetup.RequestHeader, "0");

        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode);
    }
}
