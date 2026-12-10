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
    public Task<int> IngestAsync(string body, CancellationToken ct) => IngestAsync(body, afterId: null, ct);

    /// <param name="afterId">Si se da, se descartan los eventos con ese id o uno menor.</param>
    public async Task<int> IngestAsync(string body, long? afterId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body)) return 0;

        if (!SizerEventParser.TryParse(body, out var events))
        {
            // Formato no reconocido: se guarda tal cual para revisarlo, no se pierde.
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
            return await inbox.TryAddAsync(Source, $"raw:{hash}", UnparsedType, body, null, ct) ? 1 : 0;
        }

        // En orden de id: el cursor de la recuperación es el último evento guardado, y el Sizer no garantiza el orden
        // de su respuesta. Dentro de una misma respuesta todos son de la misma numeración, así que el id marca el tiempo.
        var added = 0;
        foreach (var e in events.Where(e => afterId is null || e.Id > afterId).OrderBy(e => e.Id))
        {
            var isNew = await inbox.TryAddAsync(
                Source, SizerEventKeys.For(e), e.EventName, SizerEventParser.Serialize(e), e.Id, ct);
            if (isNew) added++;
        }
        return added;
    }
}
