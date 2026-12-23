using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Str.Api.Security;
using Str.Infrastructure.Audit;
using Str.Infrastructure.Persistence;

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
            await log.RecordNowAsync(new AuditEvent(AuditActions.LotRegistered, "ok", UserName: "ana", Target: "L-1"), default);
            await log.RecordNowAsync(new AuditEvent(AuditActions.UserCreated, "ok", UserName: "ana", Target: "pepe"), default);
            await log.RecordNowAsync(new AuditEvent(AuditActions.LotRegistered, "ok", UserName: "luis", Target: "L-3"), default);
        }

        var byUser = await calidad.GetFromJsonAsync<JsonElement[]>("/api/audit?user=ana");
        Assert.Equal(["pepe", "L-1"], byUser!.Select(e => e.GetProperty("target").GetString()));

        var byAction = await calidad.GetFromJsonAsync<JsonElement[]>("/api/audit?action=lot-registered&limit=1");
        Assert.Equal("L-3", Assert.Single(byAction!).GetProperty("target").GetString());

        var future = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(1).ToString("O"));
        Assert.Empty((await calidad.GetFromJsonAsync<JsonElement[]>($"/api/audit?from={future}"))!);
        // Y hasta una hora antes de que existieran: nada. Si se ignorara «to», vendría toda la bitácora.
        var past = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(-1).ToString("O"));
        Assert.Empty((await calidad.GetFromJsonAsync<JsonElement[]>($"/api/audit?to={past}"))!);
        Assert.Equal(3, (await calidad.GetFromJsonAsync<JsonElement[]>($"/api/audit?to={future}&user=ana"))!.Length
            + (await calidad.GetFromJsonAsync<JsonElement[]>($"/api/audit?to={future}&user=luis"))!.Length);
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
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var log = scope.ServiceProvider.GetRequiredService<AuditLog>();
            var db = scope.ServiceProvider.GetRequiredService<StrDbContext>();
            for (var i = 1; i <= 1001; i++)
                log.Add(new AuditEvent(AuditActions.LotRegistered, "ok", UserName: "ana", Target: $"L-{i}"));
            await db.SaveChangesAsync();
        }

        // Más de 1000 en la bitácora: el tope corta en 1000, las más recientes.
        var capped = await admin.GetFromJsonAsync<JsonElement[]>("/api/audit?action=lot-registered&limit=50000");
        Assert.Equal(1000, capped!.Length);
        Assert.Equal("L-1001", capped[0].GetProperty("target").GetString());
        Assert.Equal("L-2", capped[^1].GetProperty("target").GetString());

        // Cero o negativo da una fila, no un error ni todo.
        foreach (var limit in new[] { 0, -5 })
            Assert.Single((await admin.GetFromJsonAsync<JsonElement[]>($"/api/audit?action=lot-registered&limit={limit}"))!);
    }
}
