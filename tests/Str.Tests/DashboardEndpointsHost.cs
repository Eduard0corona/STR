using Microsoft.Extensions.Hosting;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Str.Api;
using Str.Api.Hubs;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Str.Api.Security;
using Str.Infrastructure.Audit;
using Str.Infrastructure.Identity;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

/// <summary>
/// Un host con la autenticación real (Identity, cookie, políticas) sobre https://localhost, para probar el inicio de
/// sesión y qué puede hacer cada rol. Los clientes guardan la cookie como un navegador.
/// </summary>
public sealed class DashboardEndpointsHost : IAsyncDisposable
{
    public const string Password = "caballo-verde-lima";
    private readonly string _root = Directory.CreateTempSubdirectory("str-dashboard-host-").FullName;
    private readonly List<HttpClient> _clients = [];
    private WebApplication _app = null!;

    public IServiceProvider Services => _app.Services;
    public TestServer Server => _app.GetTestServer();

    /// <param name="configure">Servicios extra que piden los endpoints que se mapean.</param>
    /// <param name="setting">Un valor de configuración, como el de str.env.</param>
    /// <param name="map">Los endpoints del dashboard que se prueban, además de los de sesión.</param>
    public static async Task<DashboardEndpointsHost> StartAsync(
        PostgresFixture pg, TimeProvider? time = null, Action<IServiceCollection>? configure = null,
        Action<WebApplication>? map = null, (string Key, string Value)? setting = null)
    {
        var host = new DashboardEndpointsHost();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            ContentRootPath = host._root,
        });
        if (setting is { } s) builder.Configuration[s.Key] = s.Value;
        builder.WebHost.UseTestServer(o => o.BaseAddress = new Uri("https://localhost/"));
        // Como en Development (dotnet run): en Production ASP.NET Core no revisa que un singleton no tome un servicio
        // scoped. Valida lo que registra este host; la composición completa de Program.cs la valida StrCompositionTests.
        builder.Host.UseDefaultServiceProvider(o => { o.ValidateScopes = true; o.ValidateOnBuild = true; });
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
        builder.Services.AddDbContext<StrDbContext>(o => o.UseNpgsql(pg.ConnectionString));
        builder.Services.AddScoped<AuditLog>();
        if (time is not null)
        {
            builder.Services.RemoveAll<TimeProvider>();
            builder.Services.AddSingleton(time);
        }
        builder.Services.AddStrJson();
        builder.Services.AddStrAuth(builder.Configuration);
        // Como Program.cs: la administración de usuarios cierra las conexiones del hub del usuario que cambia.
        builder.Services.AddSingleton<HubSessions>();
        configure?.Invoke(builder.Services);
        host._app = builder.Build();
        host._app.UseStrAuth();
        AuthEndpoints.Map(host._app);
        map?.Invoke(host._app);
        await host._app.StartAsync();
        return host;
    }

    /// <summary>Un cliente sin sesión que guarda cookies.</summary>
    public HttpClient NewClient()
    {
        var client = new HttpClient(new CookieHandler(Server.CreateHandler())) { BaseAddress = new Uri("https://localhost/") };
        _clients.Add(client);
        return client;
    }

    public async Task<StrUser> CreateUserAsync(string userName, params string[] roles)
    {
        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<long>>>();
        var user = new StrUser { UserName = userName, DisplayName = userName };
        var created = await users.CreateAsync(user, Password);
        if (!created.Succeeded) throw new InvalidOperationException(string.Join("; ", created.Errors.Select(e => e.Description)));
        foreach (var role in roles)
        {
            if (!await roleManager.RoleExistsAsync(role)) await roleManager.CreateAsync(new IdentityRole<long>(role));
            await users.AddToRoleAsync(user, role);
        }
        return user;
    }

    /// <summary>Crea el usuario con esos roles, inicia sesión y devuelve el cliente con la cookie.</summary>
    public async Task<HttpClient> SignedInAs(string userName, params string[] roles)
    {
        await CreateUserAsync(userName, roles);
        var client = NewClient();
        var response = await client.PostAsJsonAsync("/auth/login", new { userName, password = Password });
        response.EnsureSuccessStatusCode();
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var c in _clients) c.Dispose();
        await _app.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>Guarda y manda las cookies, como un navegador; agrega el header contra CSRF que manda el dashboard.</summary>
    /// <summary>
    /// Para probar la defensa contra CSRF: el request lleva la cookie de la sesión pero no X-STR-Request, como un
    /// formulario de otro sitio, que no puede mandar headers propios.
    /// </summary>
    public static readonly HttpRequestOptionsKey<bool> WithoutRequestHeader = new("str-without-request-header");

    private sealed class CookieHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly CookieContainer _cookies = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var header = _cookies.GetCookieHeader(request.RequestUri!);
            if (!string.IsNullOrEmpty(header)) request.Headers.Add("Cookie", header);
            var omit = request.Options.TryGetValue(WithoutRequestHeader, out var without) && without;
            if (request.Method != HttpMethod.Get && !omit && !request.Headers.Contains(AuthSetup.RequestHeader))
                request.Headers.Add(AuthSetup.RequestHeader, "1");
            var response = await base.SendAsync(request, ct);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
                foreach (var v in values) _cookies.SetCookies(request.RequestUri!, v);
            return response;
        }
    }
}
