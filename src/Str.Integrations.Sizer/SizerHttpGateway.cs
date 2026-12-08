using System.Text;
using System.Text.Json;
using Str.Application.Abstractions;

namespace Str.Integrations.Sizer;

/// <summary>
/// Cliente de SizerService (Web API JSON, Sizer 14). La BaseAddress se configura en Program.cs.
/// La API del Sizer es de un solo hilo: no llamar en ciclos. Cada llamada pasa por <see cref="SizerCallGate"/>.
/// </summary>
public sealed class SizerHttpGateway(HttpClient http, SizerCallGate gate) : ISizerGateway
{
    private const string Root = "SizerService/api/";

    public Task<string> GetStagedBatchesJsonAsync(CancellationToken ct) => GetAsync("GetStagedBatches", ct);

    public Task<string> GetOutletsJsonAsync(CancellationToken ct) => GetAsync("GetOutlets", ct);

    public Task<IReadOnlyList<SizerBatchInfo>> GetCurrentBatchesAsync(CancellationToken ct) =>
        GetAsync("GetCurrentBatches", ParseCurrentBatches, ct);

    private static IReadOnlyList<SizerBatchInfo> ParseCurrentBatches(string body)
    {
        var result = new List<SizerBatchInfo>();
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            var id = el.TryGetProperty("Id", out var idEl) && idEl.ValueKind == JsonValueKind.Number
                && idEl.TryGetInt32(out var n) ? n : -1;
            var guid = el.TryGetProperty("Guid", out var g) && g.ValueKind == JsonValueKind.String
                && Guid.TryParse(g.GetString(), out var parsed) ? parsed : Guid.Empty;
            var name = el.TryGetProperty("Name", out var nm) && nm.ValueKind == JsonValueKind.String
                ? nm.GetString() ?? "" : "";
            result.Add(new SizerBatchInfo(id, guid, name));
        }
        return result;
    }

    public async Task<int> ChangeBatchAsync(string batchName, CancellationToken ct)
    {
        // Solo el nombre: el Sizer arrastra del lote anterior lo que no se especifica
        // (variedad, productor, layout). PENDIENTE de confirmar contra la planta.
        var payload = JsonSerializer.Serialize(new { Name = batchName, AvoidLayoutChange = true });

        // La respuesta se revisa dentro de la compuerta: un 200 que no trae un id es una falla del Sizer, y así queda en
        // el estado del dashboard como tal.
        return await gate.RunAsync("ChangeBatch", async c =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Root + "ChangeBatch");
            request.Headers.Accept.ParseAdd("application/json");
            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, c);
            var text = await response.Content.ReadAsStringAsync(c);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"ChangeBatch respondió {(int)response.StatusCode}: {text}");

            using var doc = JsonDocument.Parse(text);
            var el = doc.RootElement;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var id)) return id;
            throw new InvalidOperationException($"Respuesta inesperada de ChangeBatch: {text}");
        }, ct);
    }

    private Task<string> GetAsync(string method, CancellationToken ct) => GetAsync(method, body => body, ct);

    /// <summary>La respuesta se interpreta dentro de la compuerta: si no es lo esperado, la llamada cuenta como fallida.</summary>
    private Task<T> GetAsync<T>(string method, Func<string, T> parse, CancellationToken ct) => gate.RunAsync(method, async c =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Root + method);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, c);
        response.EnsureSuccessStatusCode();
        return parse(await response.Content.ReadAsStringAsync(c));
    }, ct);
}
