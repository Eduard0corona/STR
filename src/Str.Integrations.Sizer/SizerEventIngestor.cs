using System.Security.Cryptography;
using System.Text;
using Str.Application.Abstractions;

namespace Str.Integrations.Sizer;

/// <summary>Convierte un cuerpo JSON del Sizer en mensajes de inbox, uno por evento.</summary>
public sealed class SizerEventIngestor(IInbox inbox)
{
    public const string Source = "sizer";
    public const string UnparsedType = "unparsed";

    /// <summary>Devuelve cuántos mensajes nuevos se guardaron (los repetidos no cuentan).</summary>
    public async Task<int> IngestAsync(string body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body)) return 0;

        if (!SizerEventParser.TryParse(body, out var events))
        {
            // Formato no reconocido: se guarda tal cual para revisarlo, no se pierde.
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
            return await inbox.TryAddAsync(Source, $"raw:{hash}", UnparsedType, body, null, ct) ? 1 : 0;
        }

        var added = 0;
        foreach (var e in events)
        {
            var isNew = await inbox.TryAddAsync(
                Source, SizerEventKeys.For(e), e.EventName, SizerEventParser.Serialize(e), e.Id, ct);
            if (isNew) added++;
        }
        return added;
    }
}
