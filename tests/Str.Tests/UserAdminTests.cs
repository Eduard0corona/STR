using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>
/// La administración de usuarios: altas con contraseña temporal, roles, contraseña nueva, desactivar. Nada se borra, y
/// siempre queda al menos un administrador activo.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class UserAdminTests(PostgresFixture pg) : IAsyncLifetime
{
    private DashboardEndpointsHost _host = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _host = await DashboardEndpointsHost.StartAsync(pg, map: app =>
        {
            UserAdminEndpoints.Map(app);
            app.MapGet("/api/probe", () => "ok").RequireAuthorization(Policies.ViewOperation);
        });
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private async Task<JsonElement> UserRow(HttpClient admin, string userName) =>
        (await admin.GetFromJsonAsync<JsonElement[]>("/api/admin/users"))!.Single(u => u.GetProperty("userName").GetString() == userName);

    [Fact]
    public async Task Creating_a_user_requires_a_temporary_password_and_audits()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);

        var created = await admin.PostAsJsonAsync("/api/admin/users",
            new { userName = "luis", displayName = "Luis Pérez", roles = new[] { Roles.Operador }, temporaryPassword = "temporal-larga-123" });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var row = await UserRow(admin, "luis");
        Assert.Equal("Luis Pérez", row.GetProperty("displayName").GetString());
        Assert.Equal(Roles.Operador, row.GetProperty("roles")[0].GetString());
        Assert.True(row.GetProperty("isActive").GetBoolean());
        var luis = _host.NewClient();
        var login = await luis.PostAsJsonAsync("/auth/login", new { userName = "luis", password = "temporal-larga-123" });
        Assert.True((await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChangePassword").GetBoolean());
        await using var db = pg.CreateContext();
        var entry = await db.AuditLog.SingleAsync(a => a.Action == "user-created");
        Assert.Equal(("jefe", "luis"), (entry.UserName, entry.Target));
    }

    [Fact]
    public async Task Unknown_roles_are_rejected()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);

        var response = await admin.PostAsJsonAsync("/api/admin/users",
            new { userName = "luis", displayName = "Luis", roles = new[] { "Jefe" }, temporaryPassword = "temporal-larga-123" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Only_admins_administer()
    {
        var supervisor = await _host.SignedInAs("ana", Roles.Supervisor);

        Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.GetAsync("/api/admin/users")).StatusCode);
    }

    [Fact]
    public async Task Changing_roles_applies_on_the_next_request()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        var luis = await _host.SignedInAs("luis", Roles.Operador);
        var id = (await UserRow(admin, "luis")).GetProperty("id").GetInt64();

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsJsonAsync($"/api/admin/users/{id}/roles", new { roles = new[] { Roles.Calidad } })).StatusCode);

        var me = await luis.GetFromJsonAsync<JsonElement>("/auth/me");
        Assert.Equal(Roles.Calidad, me.GetProperty("roles")[0].GetString());
    }

    [Fact]
    public async Task The_last_admin_cannot_be_removed()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        var id = (await UserRow(admin, "jefe")).GetProperty("id").GetInt64();

        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PutAsJsonAsync($"/api/admin/users/{id}/roles", new { roles = new[] { Roles.Soporte } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/admin/users/{id}/deactivate", null)).StatusCode);
    }

    [Fact]
    public async Task Deactivating_ends_the_session_on_the_next_request()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        var luis = await _host.SignedInAs("luis", Roles.Operador);
        Assert.Equal("ok", await luis.GetStringAsync("/api/probe"));
        var id = (await UserRow(admin, "luis")).GetProperty("id").GetInt64();

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/users/{id}/deactivate", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await luis.GetAsync("/api/probe")).StatusCode);
        Assert.False((await UserRow(admin, "luis")).GetProperty("isActive").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/users/{id}/activate", null)).StatusCode);
        Assert.True((await UserRow(admin, "luis")).GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task A_password_reset_forces_a_change_at_next_login()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        await _host.CreateUserAsync("luis", Roles.Operador);
        var id = (await UserRow(admin, "luis")).GetProperty("id").GetInt64();

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PostAsJsonAsync($"/api/admin/users/{id}/password", new { temporaryPassword = "otra-temporal-456" })).StatusCode);

        var login = await _host.NewClient().PostAsJsonAsync("/auth/login", new { userName = "luis", password = "otra-temporal-456" });
        Assert.True((await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChangePassword").GetBoolean());
    }
}
