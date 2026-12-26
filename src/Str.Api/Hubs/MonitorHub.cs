using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Str.Application.Abstractions;

namespace Str.Api.Hubs;

/// <summary>
/// El tiempo real del dashboard. La sesión se revisa al conectarse, y un WebSocket abierto ya no vuelve a pasar por
/// ahí: por eso cada conexión queda anotada con su usuario, para cerrarla cuando un administrador lo cambia.
/// </summary>
public sealed class MonitorHub(HubSessions sessions) : Hub
{
    /// <summary>
    /// Las conexiones de Soporte y Admin (la política Technical). Lo que solo ve la vista Técnico, como el cuerpo de cada
    /// evento del Sizer, sale a este grupo y no a todos: el hub admite a Operación (operadores y pantallas de la línea),
    /// y por HTTP ese dato pide Technical (GET /api/sizer-events).
    /// </summary>
    public const string TechnicalGroup = "technical";

    public override async Task OnConnectedAsync()
    {
        sessions.Add(Context);
        // Los roles se leen al conectarse: si cambian, HubSessions cierra la conexión y la nueva entra con los de hoy.
        if (Str.Api.Security.Policies.RolesOf[Str.Api.Security.Policies.Technical].Any(r => Context.User?.IsInRole(r) == true))
            await Groups.AddToGroupAsync(Context.ConnectionId, TechnicalGroup);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        sessions.Remove(Context);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>
/// Las conexiones abiertas del hub, por usuario. Desactivar a alguien, cambiarle los roles o darle una contraseña
/// temporal cierra las suyas al momento: si no, un cliente que dejó el WebSocket abierto seguiría recibiendo avisos
/// con estaciones, lotes y pesos. El dashboard vuelve a conectarse solo, y la sesión se revisa otra vez al entrar.
/// </summary>
public sealed class HubSessions
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, HubCallerContext>> _byUser = new();

    public void Add(HubCallerContext context)
    {
        if (context.UserIdentifier is not { } user) return;
        _byUser.GetOrAdd(user, _ => new())[context.ConnectionId] = context;
    }

    public void Remove(HubCallerContext context)
    {
        if (context.UserIdentifier is { } user && _byUser.TryGetValue(user, out var connections))
            connections.TryRemove(context.ConnectionId, out _);
    }

    /// <summary>Cierra las conexiones abiertas del usuario. Devuelve cuántas cerró.</summary>
    public int Close(long userId) => Close(userId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Cierra las de una pantalla registrada: revocarla la saca también del tiempo real.</summary>
    public int CloseDevice(long deviceId) => Close(StrUserIdProvider.DeviceKey(deviceId));

    private int Close(string key)
    {
        if (!_byUser.TryRemove(key, out var connections))
            return 0;
        foreach (var context in connections.Values) context.Abort();
        return connections.Count;
    }
}

/// <summary>Uno por operación (scoped): acumula los avisos y los envía al confirmar.</summary>
public sealed class SignalRNotifier(IHubContext<MonitorHub> hub) : IRealtimeNotifier
{
    /// <summary>Los avisos que solo recibe el grupo técnico (MonitorHub.TechnicalGroup); los demás van a todos.</summary>
    public static readonly IReadOnlySet<string> TechnicalEvents = new HashSet<string>(StringComparer.Ordinal) { "sizerEvent" };

    private readonly List<(string Name, object Payload)> _pending = [];

    public void Queue(string eventName, object payload) => _pending.Add((eventName, payload));

    public async Task FlushAsync(CancellationToken ct)
    {
        var batch = _pending.ToList();
        _pending.Clear();
        foreach (var (name, payload) in batch)
        {
            var clients = TechnicalEvents.Contains(name) ? hub.Clients.Group(MonitorHub.TechnicalGroup) : hub.Clients.All;
            await clients.SendAsync(name, payload, ct);
        }
    }
}

/// <summary>
/// Con quién se agrupa cada conexión del hub: una persona por su id, una pantalla por «device:id». Sin esto, una pantalla
/// no tendría identificador y revocarla no cerraría su tiempo real.
/// </summary>
public sealed class StrUserIdProvider : IUserIdProvider
{
    public static string DeviceKey(long id) => "device:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string? GetUserId(HubConnectionContext connection) => UserIdOf(connection.User);

    public static string? UserIdOf(System.Security.Claims.ClaimsPrincipal user) =>
        user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
        ?? (Str.Api.Security.DeviceClaims.IdOf(user) is { } id ? DeviceKey(id) : null);
}
