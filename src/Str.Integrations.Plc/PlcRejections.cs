using System.Text;
using Microsoft.Extensions.Logging;
using Str.Application.Abstractions;

namespace Str.Integrations.Plc;

/// <summary>Un request del PLC que STR no aceptó. Station y RequestId van limpios: pueden venir de un request mal formado.</summary>
public sealed record PlcRejection(
    DateTimeOffset At, string Endpoint, int StatusCode, string? Station, string? RequestId, string Reason);

/// <summary>
/// Los requests del PLC que STR rechazó (400 o 409), para verlos en la vista Técnico y en el diagnóstico sin entrar al
/// servidor: cuando el mecatrónico conecte el PLC, lo primero será saber por qué STR no acepta algo. Se guardan en la base
/// para que sigan ahí después de reiniciar STR, y el log guarda cada uno aunque la base no responda.
/// </summary>
public sealed class PlcRejections(IRejectedRequestLog store, TimeProvider time, ILogger<PlcRejections>? log = null)
{
    public const int MaxIdLength = 64;
    public const int MaxReasonLength = 300;

    /// <summary>
    /// La columna tiene 100; Clean agrega «…» al recortar. El endpoint ya no es siempre una constante del código: el del
    /// tope de 64 KB es la ruta que mandó quien sea (IntegrationLimits).
    /// </summary>
    public const int MaxEndpointLength = 99;

    /// <summary>
    /// Cuánto espera a la base antes de contestar. El PLC recibe su 400 o su 409 de todos modos: si la base no responde,
    /// el rechazo queda solo en el log, y el PLC no espera de más por un registro que no cambia la trazabilidad.
    /// </summary>
    public static readonly TimeSpan StoreTimeout = TimeSpan.FromSeconds(2);

    public async Task<PlcRejection> RecordAsync(string endpoint, int statusCode, string? station, string? requestId, string reason)
    {
        var rejection = new PlcRejection(
            time.GetUtcNow(), Clean(endpoint, MaxEndpointLength) ?? "", statusCode, Clean(station, MaxIdLength), Clean(requestId, MaxIdLength),
            Clean(reason, MaxReasonLength) ?? "");
        log?.LogWarning("Request del PLC rechazado con {StatusCode} en {Endpoint} (estación {Station}, id {RequestId}): {Reason}",
            rejection.StatusCode, rejection.Endpoint, rejection.Station, rejection.RequestId, rejection.Reason);
        try
        {
            // Sin el token del request: si el PLC corta la conexión, el rechazo se guarda igual.
            using var timeout = new CancellationTokenSource(StoreTimeout, time);
            await store.RecordAsync(new RejectedRequest(
                PlcEventIngestor.Source, rejection.At, rejection.Endpoint, rejection.StatusCode, rejection.Station,
                rejection.RequestId, rejection.Reason), timeout.Token);
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "No se pudo guardar en la base el rechazo de {Endpoint}: queda solo en el log", rejection.Endpoint);
        }
        return rejection;
    }

    /// <summary>Del más reciente al más viejo.</summary>
    public async Task<IReadOnlyList<PlcRejection>> RecentAsync(int limit, CancellationToken ct) =>
        (await store.RecentAsync(PlcEventIngestor.Source, limit, ct))
            .Select(r => new PlcRejection(r.At, r.Endpoint, r.StatusCode, r.Station, r.RequestId, r.Reason))
            .ToList();

    /// <summary>
    /// Sin caracteres de control ni mitades de un carácter, y con tope de largo: el texto sale en la vista Técnico, en el
    /// diagnóstico y en el log, y se guarda en la base. Un salto de línea en un request mal formado no puede partir una
    /// línea del diagnóstico ni del log, y PostgreSQL no guarda el carácter nulo ni un surrogate suelto.
    /// </summary>
    public static string? Clean(string? value, int max)
    {
        if (value is null) return null;
        var text = new StringBuilder(Math.Min(value.Length, max + 1));
        for (var i = 0; i < value.Length; i++)
        {
            if (text.Length >= max) return text.Append('…').ToString();
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                // Un carácter fuera del plano básico ocupa dos: entra completo o no entra.
                if (text.Length + 2 > max) return text.Append('…').ToString();
                text.Append(c).Append(value[++i]);
            }
            else text.Append(char.IsControl(c) || char.IsSurrogate(c) ? '?' : c);
        }
        return text.ToString();
    }
}
