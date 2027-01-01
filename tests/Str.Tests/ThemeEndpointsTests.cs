using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Str.Api;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>El tema de color de la planta (ADR 0028): lo elige un dueño, lo ven todos y queda en la bitácora.</summary>
[Collection(PostgresCollection.Name)]
public sealed class ThemeEndpointsTests(PostgresFixture pg) : IAsyncLifetime
{
    private DashboardEndpointsHost _host = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _host = await DashboardEndpointsHost.StartAsync(pg, configure: s => DashboardAuthorizationTests.AddDashboardServices(s, pg),
            map: Endpoints.MapStrEndpoints);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private NotificationProbe Probe => _host.Services.GetRequiredService<NotificationProbe>();

    /// <summary>El tema que ve alguien sin sesión, como el inicio de sesión.</summary>
    private async Task<string?> CurrentTheme() =>
        (await _host.NewClient().GetFromJsonAsync<JsonElement>("/api/theme")).GetProperty("theme").GetString();

    private static Task<HttpResponseMessage> Choose(HttpClient client, string? theme) =>
        client.PutAsJsonAsync("/api/theme", new { theme });

    [Fact]
    public async Task Without_a_session_the_theme_can_be_read_and_nothing_else_is_said()
    {
        var body = await _host.NewClient().GetFromJsonAsync<JsonElement>("/api/theme");

        Assert.Equal("petroleo", body.GetProperty("theme").GetString());
        // Quién lo cambió y cuándo no sale sin sesión.
        Assert.Single(body.EnumerateObject());
    }

    [Theory]
    [InlineData("  Empacadora Ñandú ", "Empacadora Ñandú")]
    [InlineData("", "")]
    public async Task The_sign_in_page_gets_the_name_of_the_plant_without_a_session(string configured, string expected)
    {
        await using var host = await DashboardEndpointsHost.StartAsync(pg,
            configure: s => DashboardAuthorizationTests.AddDashboardServices(s, pg), map: Endpoints.MapStrEndpoints,
            setting: (ThemeEndpoints.PlantNameKey, configured));

        var body = await host.NewClient().GetFromJsonAsync<JsonElement>("/api/plant");

        Assert.Equal(expected, body.GetProperty("name").GetString());
        Assert.Single(body.EnumerateObject());
    }

    [Fact]
    public async Task An_owner_changes_the_theme_for_everyone_and_it_is_audited()
    {
        var owner = await _host.SignedInAs("rosa", Roles.Duenos);

        Assert.Equal(HttpStatusCode.NoContent, (await Choose(owner, "noche")).StatusCode);

        Assert.Equal("noche", await CurrentTheme());
        await using var db = pg.CreateContext();
        var entry = await db.AuditLog.SingleAsync(a => a.Action == "theme-changed");
        Assert.Equal(("rosa", "Noche", "ok", "antes: Petróleo"), (entry.UserName, entry.Target, entry.Result, entry.Detail));
    }

    [Fact]
    public async Task Open_screens_are_told_after_the_change_is_saved()
    {
        var owner = await _host.SignedInAs("rosa", Roles.Duenos);
        string? savedWhenNotified = null;
        Probe.OnFlush = async () => savedWhenNotified = await CurrentTheme();

        await Choose(owner, "cobalto");

        Assert.Equal("cobalto", savedWhenNotified);
        Assert.Equal([ThemeEndpoints.ChangedEvent], Probe.Flushed);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData(Roles.Operador, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Supervisor, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Calidad, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Soporte, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Admin, HttpStatusCode.Forbidden)]
    public async Task Only_owners_change_the_theme(string? role, HttpStatusCode expected)
    {
        var client = role is null ? _host.NewClient() : await _host.SignedInAs("ana", role);

        Assert.Equal(expected, (await Choose(client, "noche")).StatusCode);
        Assert.Equal("petroleo", await CurrentTheme());
    }

    [Theory]
    [InlineData("rosa-mexicano")]
    [InlineData("Noche")]
    [InlineData("")]
    [InlineData(null)]
    public async Task An_unknown_theme_is_rejected_and_changes_nothing(string? theme)
    {
        var owner = await _host.SignedInAs("rosa", Roles.Duenos);

        Assert.Equal(HttpStatusCode.BadRequest, (await Choose(owner, theme)).StatusCode);

        Assert.Equal("petroleo", await CurrentTheme());
        Assert.Empty(Probe.Flushed);
    }

    [Fact]
    public async Task Choosing_the_theme_in_use_is_not_a_change()
    {
        var owner = await _host.SignedInAs("rosa", Roles.Duenos);

        Assert.Equal(HttpStatusCode.NoContent, (await Choose(owner, "petroleo")).StatusCode);

        await using var db = pg.CreateContext();
        Assert.False(await db.AuditLog.AnyAsync(a => a.Action == "theme-changed"));
        Assert.Empty(Probe.Flushed);
    }

    [Fact]
    public async Task The_database_admits_a_single_theme()
    {
        await using var db = pg.CreateContext();

        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("INSERT INTO plant_theme (id, theme) VALUES (2, 'noche')"));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }
}
