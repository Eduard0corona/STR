using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Str.Api.Security;
using Str.Infrastructure.Identity;

namespace Str.Tests;

/// <summary>Iniciar y cerrar sesión, cambiar la contraseña temporal, y lo que queda en la bitácora.</summary>
[Collection(PostgresCollection.Name)]
public sealed class AuthEndpointsTests(PostgresFixture pg) : IAsyncLifetime
{
    private DashboardEndpointsHost _host = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _host = await DashboardEndpointsHost.StartAsync(pg, map: app =>
        {
            Str.Api.Endpoints.MapHealth(app);
            app.MapGet("/api/probe", () => "ok").RequireAuthorization(Policies.ViewOperation);
        });
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private async Task<string[]> AuditActions(string userName)
    {
        await using var db = pg.CreateContext();
        return await db.AuditLog.Where(a => a.UserName == userName).OrderBy(a => a.Id).Select(a => a.Action + ":" + a.Result).ToArrayAsync();
    }

    [Fact]
    public async Task Login_ok_sets_the_cookie_and_audits()
    {
        await _host.CreateUserAsync("ana", Roles.Supervisor);
        var client = _host.NewClient();

        var response = await client.PostAsJsonAsync("/auth/login", new { userName = "ana", password = DashboardEndpointsHost.Password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("__Host-str=", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        var me = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ana", me.GetProperty("userName").GetString());
        Assert.Equal(Roles.Supervisor, me.GetProperty("roles")[0].GetString());
        Assert.Equal("ok", await client.GetStringAsync("/api/probe"));
        Assert.Equal(["login:ok"], await AuditActions("ana"));
    }

    [Fact]
    public async Task Wrong_password_is_401_and_audited()
    {
        await _host.CreateUserAsync("ana", Roles.Supervisor);

        var response = await _host.NewClient().PostAsJsonAsync("/auth/login", new { userName = "ana", password = "otra-contraseña-mala" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Usuario o contraseña incorrectos.", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.Equal(["login-failed:fail"], await AuditActions("ana"));
    }

    [Fact]
    public async Task An_unknown_user_gets_the_same_answer()
    {
        var response = await _host.NewClient().PostAsJsonAsync("/auth/login", new { userName = "nadie", password = "otra-contraseña-mala" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Usuario o contraseña incorrectos.", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        // Lo escrito como usuario no se guarda: a veces es la contraseña, en el campo equivocado.
        await using var db = pg.CreateContext();
        var entry = await db.AuditLog.SingleAsync(a => a.Action == "login-failed");
        Assert.Null(entry.UserName);
        Assert.Equal("usuario desconocido", entry.Detail);
    }

    [Fact]
    public async Task Changing_the_password_ends_the_other_sessions()
    {
        await _host.CreateUserAsync("ana", Roles.Supervisor);
        var stolen = _host.NewClient();
        var own = _host.NewClient();
        foreach (var c in new[] { stolen, own })
            await c.PostAsJsonAsync("/auth/login", new { userName = "ana", password = DashboardEndpointsHost.Password });
        Assert.Equal("ok", await stolen.GetStringAsync("/api/probe"));

        var changed = await own.PostAsJsonAsync("/auth/password", new { current = DashboardEndpointsHost.Password, @new = "nueva-frase-de-temporada" });

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal("ok", await own.GetStringAsync("/api/probe"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await stolen.GetAsync("/api/probe")).StatusCode);
    }

    [Fact]
    public async Task A_wrong_current_password_counts_toward_the_lockout()
    {
        var client = await _host.SignedInAs("ana", Roles.Supervisor);

        for (var i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync("/auth/password", new { current = $"adivina-{i}-xxxxxx", @new = "nueva-frase-de-temporada" })).StatusCode);
        var fifth = await client.PostAsJsonAsync("/auth/password", new { current = "adivina-5-xxxxxx", @new = "nueva-frase-de-temporada" });

        Assert.Equal(HttpStatusCode.Locked, fifth.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/probe")).StatusCode);
    }

    [Fact]
    public async Task A_deactivated_user_cannot_log_in()
    {
        var user = await _host.CreateUserAsync("ana", Roles.Supervisor);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
            var u = (await users.FindByIdAsync(user.Id.ToString()))!;
            u.IsActive = false;
            await users.UpdateAsync(u);
        }

        var response = await _host.NewClient().PostAsJsonAsync("/auth/login", new { userName = "ana", password = DashboardEndpointsHost.Password });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Usuario o contraseña incorrectos.", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Locked_user_gets_423_with_until()
    {
        await _host.CreateUserAsync("ana", Roles.Supervisor);
        var client = _host.NewClient();
        for (var i = 0; i < 5; i++)
            await client.PostAsJsonAsync("/auth/login", new { userName = "ana", password = "otra-contraseña-mala" });

        var response = await client.PostAsJsonAsync("/auth/login", new { userName = "ana", password = DashboardEndpointsHost.Password });

        Assert.Equal(HttpStatusCode.Locked, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("until").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(14));
        AssertWholeSecond(body);
        Assert.Contains("locked:fail", await AuditActions("ana"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_name_that_is_not_an_active_user_locks_like_a_real_one(bool inactive)
    {
        // Si un nombre desconocido o desactivado contestara siempre 401, el 423 tras 5 intentos diría qué usuarios existen.
        var name = "nadie";
        if (inactive)
        {
            var user = await _host.CreateUserAsync(name, Roles.Supervisor);
            await using var scope = _host.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
            var u = (await users.FindByIdAsync(user.Id.ToString()))!;
            u.IsActive = false;
            await users.UpdateAsync(u);
        }
        var client = _host.NewClient();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++)
            codes.Add((await client.PostAsJsonAsync("/auth/login", new { userName = name, password = "otra-contraseña-mala" })).StatusCode);

        // Lo mismo que un usuario real: 401 cuatro veces, 423 al quinto intento y mientras dure el bloqueo.
        Assert.Equal(
            new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized,
                HttpStatusCode.Unauthorized, HttpStatusCode.Locked, HttpStatusCode.Locked },
            codes);
        var last = await client.PostAsJsonAsync("/auth/login", new { userName = name.ToUpperInvariant(), password = "x-contraseña-mala" });
        var body = await last.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Demasiados intentos fallidos. Espera antes de volver a intentar.", body.GetProperty("error").GetString());
        Assert.True(body.GetProperty("until").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(14));
        AssertWholeSecond(body);
    }

    [Theory]
    [InlineData("desconocido")]
    [InlineData("desactivado")]
    [InlineData("real")]
    public async Task A_login_without_password_never_counts_toward_the_lockout(string kind)
    {
        // Un usuario real no cuenta un intento sin contraseña; si un nombre desconocido o desactivado sí lo contara, cinco
        // intentos vacíos darían 423 en uno y 401 en el otro.
        const string name = "vacio";
        if (kind != "desconocido")
        {
            var user = await _host.CreateUserAsync(name, Roles.Supervisor);
            if (kind == "desactivado")
            {
                await using var scope = _host.Services.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
                var u = (await users.FindByIdAsync(user.Id.ToString()))!;
                u.IsActive = false;
                await users.UpdateAsync(u);
            }
        }
        var client = _host.NewClient();
        for (var i = 0; i < 6; i++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.PostAsJsonAsync("/auth/login", new { userName = name, password = i % 2 == 0 ? "" : null })).StatusCode);

        // Y no dejaron la cuenta adelantada: el primer intento con contraseña mala sigue en 401.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/auth/login", new { userName = name, password = "otra-contraseña-mala" })).StatusCode);
    }

    [Fact]
    public async Task Two_ways_of_writing_an_unknown_name_count_together_as_identity_would_find_them()
    {
        // Identity normaliza con NFC antes de pasar a mayúsculas: el signo Kelvin (U+212A) y la «k» son el mismo usuario.
        // Si un nombre desconocido contara aparte cada forma, cuatro intentos con una y el quinto con la otra darían 401
        // donde un usuario real da 423.
        var client = _host.NewClient();
        for (var i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.PostAsJsonAsync("/auth/login", new { userName = "kevin", password = "otra-contraseña-mala" })).StatusCode);

        var fifth = await client.PostAsJsonAsync("/auth/login", new { userName = "\u212Aevin", password = "otra-contraseña-mala" });

        Assert.Equal(HttpStatusCode.Locked, fifth.StatusCode);
    }

    // El bloqueo de un usuario real sale de PostgreSQL, con microsegundos; el de un nombre desconocido, de la memoria, con
    // ticks. Si el «until» llevara sus decimales, contarlos diría cuál es cuál: por eso los dos salen al segundo.
    private static void AssertWholeSecond(JsonElement body) =>
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(Z|[+-]\d{2}:\d{2})$", body.GetProperty("until").GetString());

    [Fact]
    public async Task Temporary_password_blocks_everything_but_auth()
    {
        var user = await _host.CreateUserAsync("ana", Roles.Supervisor);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
            var u = (await users.FindByIdAsync(user.Id.ToString()))!;
            u.MustChangePassword = true;
            await users.UpdateAsync(u);
        }
        var client = _host.NewClient();
        var login = await client.PostAsJsonAsync("/auth/login", new { userName = "ana", password = DashboardEndpointsHost.Password });
        Assert.True((await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChangePassword").GetBoolean());

        var blocked = await client.GetAsync("/api/probe");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("Cambia tu contraseña temporal.", (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        // «Cambiarla» por la misma temporal no cuenta: la conoce quien la dio, y el cambio obligatorio sigue pendiente.
        var same = await client.PostAsJsonAsync("/auth/password", new { current = DashboardEndpointsHost.Password, @new = DashboardEndpointsHost.Password });
        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/probe")).StatusCode);

        var change = await client.PostAsJsonAsync("/auth/password", new { current = DashboardEndpointsHost.Password, @new = "otra-frase-larga-nueva" });
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        Assert.Equal("ok", await client.GetStringAsync("/api/probe"));
        Assert.Contains("password-changed:ok", await AuditActions("ana"));
    }

    [Fact]
    public async Task A_weak_new_password_is_400_with_the_reasons()
    {
        var client = await _host.SignedInAs("ana", Roles.Supervisor);

        var change = await client.PostAsJsonAsync("/auth/password", new { current = DashboardEndpointsHost.Password, @new = "corta" });

        Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode);
        var errors = (await change.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Contains(errors.EnumerateArray(), e => e.GetString()!.Contains("12 caracteres"));
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        var client = await _host.SignedInAs("ana", Roles.Supervisor);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/auth/logout", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/probe")).StatusCode);
        Assert.Contains("logout:ok", await AuditActions("ana"));
    }

    [Fact]
    public async Task The_eleventh_login_in_a_minute_from_one_ip_is_429()
    {
        // Un nombre distinto en cada intento: con el mismo, el quinto ya contestaría 423 por el bloqueo del nombre, y lo que
        // se prueba aquí es el límite por IP.
        var client = _host.NewClient();
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.PostAsJsonAsync("/auth/login", new { userName = $"nadie-{i}", password = "otra-contraseña-mala" })).StatusCode);

        var response = await client.PostAsJsonAsync("/auth/login", new { userName = "nadie-10", password = "otra-contraseña-mala" });

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task Health_ready_answers_only_on_loopback()
    {
        var local = await _host.Server.SendAsync(c =>
        {
            c.Request.Path = "/health/ready";
            c.Connection.RemoteIpAddress = IPAddress.Loopback;
        });
        Assert.Equal(StatusCodes.Status200OK, local.Response.StatusCode);
        var body = await JsonSerializer.DeserializeAsync<JsonElement>(local.Response.Body);
        Assert.Equal("ok", body.GetProperty("database").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("version").GetString()));

        var remote = await _host.Server.SendAsync(c =>
        {
            c.Request.Path = "/health/ready";
            c.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.5");
        });
        Assert.Equal(StatusCodes.Status404NotFound, remote.Response.StatusCode);
    }
}
