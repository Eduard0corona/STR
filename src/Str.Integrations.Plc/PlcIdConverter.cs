using System.Text.Json;
using System.Text.Json.Serialization;

namespace Str.Integrations.Plc;

/// <summary>
/// El requestId del PLC es un consecutivo entero (19 de diciembre, M3), y el PLC puede mandarlo como número
/// (<c>"requestId": 123</c>) o como texto (<c>"123"</c>). Los dos quedan como el mismo texto, así que un reenvío con la otra
/// forma sigue siendo el mismo request. Solo enteros: con decimales o exponente no sería un id.
/// </summary>
public sealed class PlcIdConverter : JsonConverter<string?>
{
    public override bool HandleNull => true;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Null => null,
            JsonTokenType.Number when reader.TryGetInt64(out var n) && n >= 0 => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => throw new JsonException("El id va como texto o como número entero no negativo."),
        };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}
