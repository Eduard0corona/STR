using System.Text.Json;

namespace Str.Integrations.Sizer;

/// <summary>ServiceEvent de la API del Sizer: Id, EventName, EventTime y EventArgs (mapa de texto).</summary>
public sealed record SizerEvent(long Id, string EventName, string? EventTime, IReadOnlyDictionary<string, string> Args)
{
    public string? Arg(string name) => Args.TryGetValue(name, out var value) ? value : null;
}

public static class SizerEventParser
{
    /// <summary>
    /// Acepta un evento, una lista, un LatestServiceEventsList ({ Events: [...] })
    /// o cualquiera de ellos envuelto en un objeto de una sola propiedad.
    /// Devuelve false si el cuerpo no tiene ninguna de esas formas.
    /// </summary>
    public static bool TryParse(string body, out IReadOnlyList<SizerEvent> events)
    {
        var list = new List<SizerEvent>();
        events = list;
        if (string.IsNullOrWhiteSpace(body)) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return Collect(doc.RootElement, list, depth: 0);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static SizerEvent? ParseSingle(string json) =>
        TryParse(json, out var events) && events.Count == 1 ? events[0] : null;

    public static string Serialize(SizerEvent e) =>
        JsonSerializer.Serialize(new { e.Id, e.EventName, e.EventTime, EventArgs = e.Args });

    private static bool Collect(JsonElement el, List<SizerEvent> list, int depth)
    {
        if (depth > 3) return false;

        if (el.ValueKind == JsonValueKind.Array)
        {
            var ok = true;
            foreach (var item in el.EnumerateArray()) ok &= Collect(item, list, depth + 1);
            return ok;
        }

        if (el.ValueKind != JsonValueKind.Object) return false;

        if (TryGet(el, "EventName", out var name) && name.ValueKind == JsonValueKind.String)
        {
            list.Add(ToEvent(el, name.GetString()!));
            return true;
        }

        if (TryGet(el, "Events", out var inner) && inner.ValueKind == JsonValueKind.Array)
            return Collect(inner, list, depth + 1);

        // Envoltura de un solo parámetro, por ejemplo { "serviceEvent": { ... } }.
        JsonElement? only = null;
        var count = 0;
        foreach (var p in el.EnumerateObject()) { only = p.Value; count++; }
        return count == 1 && Collect(only!.Value, list, depth + 1);
    }

    private static SizerEvent ToEvent(JsonElement el, string name)
    {
        long id = 0;
        if (TryGet(el, "Id", out var idEl))
        {
            if (idEl.ValueKind == JsonValueKind.Number) idEl.TryGetInt64(out id);
            else if (idEl.ValueKind == JsonValueKind.String) long.TryParse(idEl.GetString(), out id);
        }

        string? time = TryGet(el, "EventTime", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

        var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (TryGet(el, "EventArgs", out var a))
        {
            if (a.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in a.EnumerateObject()) args[p.Name] = Text(p.Value);
            }
            else if (a.ValueKind == JsonValueKind.Array)
            {
                // Formato expandido de diccionario: [ { "Key": ..., "Value": ... } ]
                foreach (var kv in a.EnumerateArray())
                {
                    if (kv.ValueKind == JsonValueKind.Object && TryGet(kv, "Key", out var k) && TryGet(kv, "Value", out var v))
                        args[Text(k)] = Text(v);
                }
            }
        }
        return new SizerEvent(id, name, time, args);
    }

    private static string Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => v.GetRawText(),
    };

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}

public static class SizerEventKeys
{
    /// <summary>
    /// Clave de idempotencia.
    /// PackComplete: BatchGuid + PackId, que identifica al pack aunque el Sizer reenvíe el evento con otro id.
    /// Resto: nombre + id + hora del evento. La hora evita chocar con ids viejos si el Sizer reinicia su numeración.
    /// </summary>
    public static string For(SizerEvent e)
    {
        if (string.Equals(e.EventName, "PackComplete", StringComparison.OrdinalIgnoreCase))
        {
            var batchGuid = e.Arg("BatchGuid");
            var packId = e.Arg("PackId");
            if (!string.IsNullOrWhiteSpace(batchGuid) && !string.IsNullOrWhiteSpace(packId))
                return $"PackComplete:{batchGuid}:{packId}";
        }
        return $"{e.EventName}:{e.Id}:{e.EventTime}";
    }
}
