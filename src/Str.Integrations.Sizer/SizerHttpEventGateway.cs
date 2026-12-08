using System.Text;
using System.Text.Json;
using Str.Application.Abstractions;

namespace Str.Integrations.Sizer;

/// <summary>
/// Cliente de SizerEventService (Web API JSON). La BaseAddress se configura en Program.cs. Cada llamada pasa por
/// <see cref="SizerCallGate"/>.
/// </summary>
public sealed class SizerHttpEventGateway(HttpClient http, SizerCallGate gate) : ISizerEventGateway
{
    private const string Root = "SizerEventService/api/";

    public Task<bool> SubscribeAsync(string eventName, string callbackUri, CancellationToken ct) =>
        PostAsync("Subscribe", new { eventName, callbackUri }, AsBool, ct);

    public Task<bool> UnsubscribeAsync(string eventName, string callbackUri, CancellationToken ct) =>
        PostAsync("UnSubscribe", new { eventName, callbackUri }, AsBool, ct);

    public Task<long> GetLastEventIdAsync(string eventName, CancellationToken ct) =>
        GetAsync($"GetLastEventId?event={Uri.EscapeDataString(eventName)}", body =>
        {
            using var doc = JsonDocument.Parse(body);
            var el = Unwrap(doc.RootElement);
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n)) return n;
            if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out n)) return n;
            throw new InvalidOperationException($"Respuesta inesperada de GetLastEventId: {body}");
        }, ct);

    public Task<string> GetEventsJsonAsync(string eventName, long from, long to, CancellationToken ct) =>
        GetAsync($"GetEvents?event={Uri.EscapeDataString(eventName)}&from={from}&to={to}", ct);

    private Task<string> GetAsync(string relative, CancellationToken ct) => GetAsync(relative, body => body, ct);

    /// <summary>
    /// La respuesta se interpreta dentro de la compuerta: si no es lo esperado, la llamada cuenta como fallida en el
    /// estado del dashboard, igual que un error de red.
    /// </summary>
    private Task<T> GetAsync<T>(string relative, Func<string, T> parse, CancellationToken ct) =>
        gate.RunAsync(relative.Split('?')[0], async c =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Root + relative);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await http.SendAsync(request, c);
            response.EnsureSuccessStatusCode();
            return parse(await response.Content.ReadAsStringAsync(c));
        }, ct);

    private Task<T> PostAsync<T>(string method, object payload, Func<string, T> parse, CancellationToken ct) =>
        gate.RunAsync(method, async c =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Root + method);
            request.Headers.Accept.ParseAdd("application/json");
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, c);
            response.EnsureSuccessStatusCode();
            return parse(await response.Content.ReadAsStringAsync(c));
        }, ct);

    private static bool AsBool(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return true;
        using var doc = JsonDocument.Parse(body);
        var el = Unwrap(doc.RootElement);
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(el.GetString(), out var b) && b,
            _ => false,
        };
    }

    // Algunas respuestas pueden venir envueltas en un objeto de una sola propiedad.
    private static JsonElement Unwrap(JsonElement el)
    {
        while (el.ValueKind == JsonValueKind.Object)
        {
            JsonElement? only = null;
            var count = 0;
            foreach (var p in el.EnumerateObject()) { only = p.Value; count++; }
            if (count != 1) break;
            el = only!.Value;
        }
        return el;
    }
}
