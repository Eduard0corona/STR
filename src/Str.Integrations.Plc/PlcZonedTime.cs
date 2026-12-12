using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Str.Integrations.Plc;

/// <summary>
/// Las horas del contrato v1 van en ISO 8601 con zona («2026-12-11T08:15:30-07:00» o «…Z»). Sin zona, System.Text.Json
/// la tomaría como hora del servidor: con el servicio en UTC y el PLC en hora local, la lectura quedaría corrida 7 h, y
/// con ella el historial del bin y la revisión de si STR corrió mientras el lote estaba en la línea.
/// </summary>
public sealed partial class PlcZonedTimeConverter : JsonConverter<DateTimeOffset>
{
    public const string Rule = "va en ISO 8601 con zona, por ejemplo 2026-12-11T08:15:30-07:00";

    [GeneratedRegex(@"(?:[Zz]|[+-]\d{2}:?\d{2})\z")]
    private static partial Regex ZonePattern();

    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        if (text is null || !ZonePattern().IsMatch(text)
            || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            throw new JsonException($"La hora {Rule}.");
        return value;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}
