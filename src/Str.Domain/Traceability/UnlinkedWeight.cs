namespace Str.Domain.Traceability;

/// <summary>
/// Un peso de recepción que no quedó en ningún bin: con el contrato provisional, porque no había lectura validada o
/// liberada sin peso en la estación; con el contrato v1, porque su lectura todavía no llega o ya tenía peso. Antes se
/// descartaba; ahora queda a la vista para que nadie lo pierda. Nunca se borra: si su lectura llega después, se liga y
/// queda la constancia.
/// </summary>
public sealed class UnlinkedWeight
{
    public const string NoReadingAvailable = "No había lectura validada o liberada sin peso en la estación.";
    public const string ReadingNotYetReceived = "Su lectura todavía no llega.";
    public const string ReadingAlreadyWeighed = "Su lectura ya tiene peso: un segundo peso sería un repesaje (E5).";

    private UnlinkedWeight() { }

    public long Id { get; private set; }
    public string Station { get; private set; } = "";
    public decimal NetWeightKg { get; private set; }
    public DateTimeOffset WeighedAt { get; private set; }

    /// <summary>La clave del evento que trajo el peso. Única: un evento deja a lo más un peso sin lectura.</summary>
    public string SourceKey { get; private set; } = "";

    /// <summary>El id de la lectura que dice el PLC (contrato v1); null con el contrato provisional.</summary>
    public string? ReadRequestId { get; private set; }

    public string Reason { get; private set; } = "";
    public long? LinkedInboundBinId { get; private set; }
    public InboundBin? LinkedInboundBin { get; private set; }
    public DateTimeOffset? LinkedAt { get; private set; }

    public static UnlinkedWeight Record(
        string station, decimal netWeightKg, DateTimeOffset weighedAt, string sourceKey, string? readRequestId,
        string reason) => new()
    {
        Station = station,
        NetWeightKg = netWeightKg,
        WeighedAt = weighedAt,
        SourceKey = sourceKey,
        ReadRequestId = readRequestId,
        Reason = reason,
    };

    /// <summary>Su lectura llegó: el peso queda en ese bin. LinkedAt es la hora de esa lectura.</summary>
    public void LinkTo(InboundBin bin, DateTimeOffset readAt)
    {
        if (LinkedAt is not null) throw new InvalidOperationException($"El peso sin lectura {Id} ya se ligó.");
        bin.SetOwnWeight(NetWeightKg, WeighedAt);
        LinkedInboundBin = bin;
        LinkedAt = readAt;
    }

    /// <summary>Su lectura llegó, pero otro peso ya quedó en ese bin.</summary>
    public void ReadingWasAlreadyWeighed() => Reason = ReadingAlreadyWeighed;
}
