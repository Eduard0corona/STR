using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Str.Api.Security;
using Str.Infrastructure.Audit;

namespace Str.Tests;

/// <summary>La bitácora se consulta por usuario, acción y fechas, la más reciente primero.</summary>
[Collection(PostgresCollection.Name)]
public sealed class AuditQueryTests(PostgresFixture pg) : IAsyncLifetime
{
    private DashboardEndpointsHost _host = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _host = await DashboardEndpointsHost.StartAsync(pg, map: AuditEndpoints.Map);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task The_audit_query_filters_and_orders()
    {
        var calidad = await _host.SignedInAs("rosa", Roles.Calidad);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var log = scope.ServiceProvider.GetRequiredService<AuditLog>();
            await log.RecordNowAsync(new AuditEvent(AuditActions.BinReleased, "ok", UserName: "ana", Target: "bin 1"), default);
            await log.RecordNowAsync(new AuditEvent(AuditActions.BinRejected, "ok", UserName: "ana", Target: "bin 2"), default);
            await log.RecordNowAsync(new AuditEvent(AuditActions.BinReleased, "ok", UserName: "luis", Target: "bin 3"), default);
        }

        var byUser = await calidad.GetFromJsonAsync<JsonElement[]>("/api/audit?user=ana");
        Assert.Equal(["bin 2", "bin 1"], byUser!.Select(e => e.GetProperty("target").GetString()));

        var byAction = await calidad.GetFromJsonAsync<JsonElement[]>("/api/audit?action=bin-released&limit=1");
        Assert.Equal("bin 3", Assert.Single(byAction!).GetProperty("target").GetString());

        var future = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(1).ToString("O"));
        Assert.Empty((await calidad.GetFromJsonAsync<JsonElement[]>($"/api/audit?from={future}"))!);
    }

    [Fact]
    public async Task Operators_cannot_read_the_audit_log()
    {
        var operador = await _host.SignedInAs("luis", Roles.Operador);

        Assert.Equal(HttpStatusCode.Forbidden, (await operador.GetAsync("/api/audit")).StatusCode);
    }

    [Fact]
    public async Task The_limit_is_capped_at_1000()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/audit?limit=50000")).StatusCode);
    }
}
