namespace Str.Domain.Traceability;

public enum ReceptionDecisionOutcome { Applied, WaitingForRead, Ignored }

/// <summary>
/// Lo que decidió el operador con el botón del panel de Rochin sobre un bin en revisión (ADR 0023). STR no decide:
/// registra lo que le manda el PLC. Se guarda cada decisión que llega, aunque no cambie nada, para que quede la
/// constancia de qué mandó el PLC y qué hizo STR con ella. Nunca se borra.
/// </summary>
public sealed class ReceptionDecision
{
    public const string Panel = "panel del PLC";

    private ReceptionDecision() { }

    public long Id { get; private set; }
    public string Station { get; private set; } = "";

    /// <summary>El requestId de la lectura que quedó en revisión.</summary>
    public string ReadRequestId { get; private set; } = "";

    public bool Released { get; private set; }

    /// <summary>Quién decidió, si el panel lo sabe; si no, null.</summary>
    public string? Operator { get; private set; }

    public DateTimeOffset DecidedAt { get; private set; }

    /// <summary>La clave del request en el inbox. Única: un request deja una sola decisión.</summary>
    public string SourceKey { get; private set; } = "";

    public ReceptionDecisionOutcome Outcome { get; private set; }

    /// <summary>Por qué no se aplicó, cuando Outcome es Ignored, o cómo se aplicó cuando no fue lo que pidió el panel.</summary>
    public string? Note { get; private set; }

    public long? InboundBinId { get; private set; }
    public InboundBin? InboundBin { get; private set; }
    public DateTimeOffset? AppliedAt { get; private set; }

    /// <summary>A nombre de quién queda la liberación o el rechazo en el bin.</summary>
    public string DecidedBy => Operator ?? Panel;

    public static ReceptionDecision Record(
        string station, string readRequestId, bool released, string? @operator, DateTimeOffset decidedAt,
        string sourceKey) => new()
    {
        Station = station,
        ReadRequestId = readRequestId,
        Released = released,
        Operator = @operator,
        DecidedAt = decidedAt,
        SourceKey = sourceKey,
        Outcome = ReceptionDecisionOutcome.WaitingForRead,
    };

    public void AppliedTo(InboundBin bin, DateTimeOffset at, string? note = null)
    {
        Note = note;
        Outcome = ReceptionDecisionOutcome.Applied;
        InboundBin = bin;
        AppliedAt = at;
    }

    public void Ignore(InboundBin? bin, string note)
    {
        Outcome = ReceptionDecisionOutcome.Ignored;
        InboundBin = bin;
        Note = note;
    }
}
