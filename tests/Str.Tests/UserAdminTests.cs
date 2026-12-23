using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Str.Api.Hubs;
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

    [Theory]
    [InlineData(257, 10)]
    [InlineData(5, 101)]
    public async Task A_name_that_does_not_fit_is_400_and_creates_nothing(int userNameLength, int displayNameLength)
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);

        // Sin revisar el largo, PostgreSQL lo rechazaba al guardar y el administrador veía un 500 sin mensaje.
        var response = await admin.PostAsJsonAsync("/api/admin/users", new
        {
            userName = new string('u', userNameLength), displayName = new string('n', displayNameLength),
            roles = new[] { Roles.Operador }, temporaryPassword = "temporal-larga-123",
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Single((await admin.GetFromJsonAsync<JsonElement[]>("/api/admin/users"))!);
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
    public async Task Removing_admin_takes_effect_in_authorization_on_the_next_request()
    {
        var jefe = await _host.SignedInAs("jefe", Roles.Admin);
        var luis = await _host.SignedInAs("luis", Roles.Admin);
        Assert.Equal(HttpStatusCode.OK, (await luis.GetAsync("/api/admin/users")).StatusCode);
        var id = (await UserRow(jefe, "luis")).GetProperty("id").GetInt64();

        Assert.Equal(HttpStatusCode.NoContent,
            (await jefe.PutAsJsonAsync($"/api/admin/users/{id}/roles", new { roles = new[] { Roles.Soporte } })).StatusCode);

        // /auth/me lee los roles de la base; la autorización, de la cookie. La cookie tiene que rehacerse con el cambio,
        // o luis seguiría administrando hasta que venza su sesión.
        Assert.Equal(HttpStatusCode.Forbidden, (await luis.GetAsync("/api/admin/users")).StatusCode);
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

    [Theory]
    [InlineData("roles")]
    [InlineData("deactivate")]
    public async Task Two_admins_removing_each_other_at_once_leave_one_admin(string how)
    {
        // Sin el bloqueo (pg_advisory_xact_lock), cada request ve al otro como «otro administrador activo» y quedan cero.
        // Varias rondas, para que las dos transacciones se encimen al menos alguna vez.
        // Cuatro rondas son 8 inicios de sesión: deja margen al límite de 10 por minuto por IP.
        for (var round = 0; round < 4; round++)
        {
            await pg.ResetAsync();
            var jefe = await _host.SignedInAs("jefe", Roles.Admin);
            var ana = await _host.SignedInAs("ana", Roles.Admin);
            var jefeId = (await UserRow(jefe, "jefe")).GetProperty("id").GetInt64();
            var anaId = (await UserRow(jefe, "ana")).GetProperty("id").GetInt64();

            Task<HttpResponseMessage> Remove(HttpClient by, long id) => how == "roles"
                ? by.PutAsJsonAsync($"/api/admin/users/{id}/roles", new { roles = new[] { Roles.Soporte } })
                : by.PostAsync($"/api/admin/users/{id}/deactivate", null);
            var answers = await Task.WhenAll(Remove(jefe, anaId), Remove(ana, jefeId));

            // Una gana. La otra se topa con el último administrador (409), o ya no tiene permiso si la primera terminó
            // antes de que se revisara su sesión (403 o 401).
            var codes = answers.Select(a => a.StatusCode).ToArray();
            Assert.Single(codes, c => c == HttpStatusCode.NoContent);
            Assert.Contains(codes, c => c is HttpStatusCode.Conflict or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized);
            await using var db = pg.CreateContext();
            var activeAdmins = await (
                from u in db.Users
                join ur in db.UserRoles on u.Id equals ur.UserId
                join r in db.Roles on ur.RoleId equals r.Id
                where r.Name == Roles.Admin && u.IsActive
                select u.Id).CountAsync();
            Assert.Equal(1, activeAdmins);
        }
    }

    [Fact]
    public async Task Deactivating_the_same_user_twice_at_once_is_not_an_error()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        await _host.CreateUserAsync("ana", Roles.Operador);
        var id = (await UserRow(admin, "ana")).GetProperty("id").GetInt64();

        // Un doble clic en «Desactivar»: antes el segundo terminaba en 500 por concurrencia.
        var answers = await Task.WhenAll(
            admin.PostAsync($"/api/admin/users/{id}/deactivate", null),
            admin.PostAsync($"/api/admin/users/{id}/deactivate", null));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.NoContent, a.StatusCode));
        Assert.False((await UserRow(admin, "ana")).GetProperty("isActive").GetBoolean());
        await using var db = pg.CreateContext();
        Assert.Equal(1, await db.AuditLog.CountAsync(a => a.Action == "user-deactivated"));
    }

    [Fact]
    public async Task Changing_the_same_user_twice_at_once_is_not_an_error()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        await _host.CreateUserAsync("ana", Roles.Operador);
        var id = (await UserRow(admin, "ana")).GetProperty("id").GetInt64();

        // Un doble clic en «Guardar» roles y otro en «Contraseña temporal»: antes el segundo de cada par contestaba un
        // error de concurrencia, en inglés, por un cambio que sí se aplicó.
        var roles = await Task.WhenAll(
            admin.PutAsJsonAsync($"/api/admin/users/{id}/roles", new { roles = new[] { Roles.Calidad } }),
            admin.PutAsJsonAsync($"/api/admin/users/{id}/roles", new { roles = new[] { Roles.Calidad } }));
        var passwords = await Task.WhenAll(
            admin.PostAsJsonAsync($"/api/admin/users/{id}/password", new { temporaryPassword = "temporal-larga-456" }),
            admin.PostAsJsonAsync($"/api/admin/users/{id}/password", new { temporaryPassword = "temporal-larga-456" }));

        Assert.All(roles.Concat(passwords), a => Assert.Equal(HttpStatusCode.NoContent, a.StatusCode));
        Assert.Equal(Roles.Calidad, (await UserRow(admin, "ana")).GetProperty("roles")[0].GetString());
    }

    [Theory]
    [InlineData("deactivate")]
    [InlineData("roles")]
    [InlineData("password")]
    public async Task Changing_a_user_closes_their_open_realtime_connections(string change)
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        var ana = await _host.CreateUserAsync("ana", Roles.Operador);
        var otro = await _host.CreateUserAsync("otro", Roles.Operador);
        // El hub revisa la sesión solo al conectarse: un WebSocket abierto seguiría recibiendo avisos.
        var hubs = _host.Services.GetRequiredService<HubSessions>();
        var anaConnection = new FakeConnection(ana.Id);
        var otherConnection = new FakeConnection(otro.Id);
        hubs.Add(anaConnection);
        hubs.Add(otherConnection);

        var response = change switch
        {
            "deactivate" => await admin.PostAsync($"/api/admin/users/{ana.Id}/deactivate", null),
            "roles" => await admin.PutAsJsonAsync($"/api/admin/users/{ana.Id}/roles", new { roles = new[] { Roles.Calidad } }),
            _ => await admin.PostAsJsonAsync($"/api/admin/users/{ana.Id}/password", new { temporaryPassword = "temporal-larga-789" }),
        };

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(anaConnection.Aborted);
        Assert.False(otherConnection.Aborted);
    }

    [Fact]
    public async Task A_refused_change_leaves_the_connections_open()
    {
        var admin = await _host.SignedInAs("jefe", Roles.Admin);
        var jefe = (await UserRow(admin, "jefe")).GetProperty("id").GetInt64();
        var connection = new FakeConnection(jefe);
        _host.Services.GetRequiredService<HubSessions>().Add(connection);

        // El último administrador no se puede desactivar: nada cambió, y su conexión sigue.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/admin/users/{jefe}/deactivate", null)).StatusCode);
        Assert.False(connection.Aborted);
    }

    /// <summary>Una conexión del hub sin red: solo importa su usuario y si se cerró.</summary>
    private sealed class FakeConnection(long userId) : HubCallerContext
    {
        public bool Aborted { get; private set; }
        public override string ConnectionId { get; } = Guid.NewGuid().ToString("N");
        public override string? UserIdentifier { get; } = userId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public override System.Security.Claims.ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } =
            new Microsoft.AspNetCore.Http.Features.FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() => Aborted = true;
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
