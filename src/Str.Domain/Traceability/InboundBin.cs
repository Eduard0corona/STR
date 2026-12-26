namespace Str.Domain.Traceability;

/// <summary>
/// ReleasedFromCsv: el PLC reenvió la lectura desde su CSV y el operador había dejado pasar el bin a mano con STR caído
/// (ADR 0023). Es un estado aparte de Released para saber cuántas lecturas entran así.
/// </summary>
public enum InboundBinStatus { Validated, PendingReview, Released, Rejected, ReleasedFromCsv }

/// <summary>
/// Una lectura de código en recepción. PROVISIONAL: una lectura equivale a un bin. Con el contrato provisional del PLC
/// el peso que llega después se asigna a la lectura más antigua sin peso de la misma estación; con el contrato v1
/// (ADR 0019) el peso trae el RequestId de su lectura y queda en su propio bin.
/// </summary>
public sealed class InboundBin
{
    private InboundBin() { }

    public long Id { get; private set; }
    public string Station { get; private set; } = "";

    /// <summary>El id que el PLC le dio a esta lectura (contrato v1). Único por estación; null en el contrato provisional.</summary>
    public string? RequestId { get; private set; }
    public string LotCode { get; private set; } = "";
    public long? LotId { get; private set; }
    public Lot? Lot { get; private set; }
    public InboundBinStatus Status { get; private set; }
    public string? ReviewReason { get; private set; }
    public decimal? NetWeightKg { get; private set; }
    public DateTimeOffset ReadAt { get; private set; }
    public DateTimeOffset? WeighedAt { get; private set; }
    public string? ReviewedBy { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }

    public static InboundBin Validated(string station, Lot lot, DateTimeOffset readAt, string? requestId = null) => new()
    {
        Station = station,
        RequestId = requestId,
        LotCode = lot.Code,
        Lot = lot,
        Status = InboundBinStatus.Validated,
        ReadAt = readAt,
    };

    public static InboundBin NeedsReview(
        string station, string lotCode, string reason, DateTimeOffset readAt, string? requestId = null) => new()
    {
        Station = station,
        RequestId = requestId,
        LotCode = lotCode,
        Status = InboundBinStatus.PendingReview,
        ReviewReason = reason,
        ReadAt = readAt,
    };

    /// <summary>Quién registró un bin que llegó del CSV del PLC: el operador lo dejó pasar mientras STR estaba caído.</summary>
    public const string FromPlcCsv = "PLC (CSV)";

    /// <summary>
    /// Una lectura que el PLC reenvía desde su CSV: STR estaba caído, el operador validó el bin a mano y lo dejó pasar, y
    /// su fruta ya entró a la línea (decisión del usuario del 22 de diciembre, ADR 0023). STR registra lo que manda el
    /// PLC: el bin queda liberado con el lote de su código, aunque no estuviera registrado o ya hubiera cerrado, y sin
    /// lote si fue «No read». <paramref name="reason"/> dice por qué STR no lo habría validado, o null si lo habría hecho.
    /// </summary>
    public static InboundBin ReleasedFromCsv(
        string station, string lotCode, Lot? lot, string? reason, DateTimeOffset readAt, string requestId) => new()
    {
        Station = station,
        RequestId = requestId,
        LotCode = lotCode,
        Lot = lot,
        Status = InboundBinStatus.ReleasedFromCsv,
        ReviewReason = reason,
        ReadAt = readAt,
        ReviewedBy = FromPlcCsv,
        ReviewedAt = readAt,
    };

    /// <summary>
    /// El PLC reenvió desde su CSV una lectura que STR ya tenía: no recibió la respuesta y el operador aceptó el bin a mano.
    /// Un bin en revisión, o uno que STR rechazó por una liberación del panel sin lote registrado, ya entró a la línea:
    /// queda liberado a mano, con el lote de su código, y conserva el motivo de la revisión.
    /// </summary>
    public void MarkReleasedFromCsv(Lot? lot, DateTimeOffset now)
    {
        if (Status is not (InboundBinStatus.PendingReview or InboundBinStatus.Rejected))
            throw new InvalidOperationException($"El bin {Id} no está en revisión ni rechazado (estado {Status}).");
        // En revisión o rechazado, el bin no tiene lote: basta con la navegación, que también sirve para un lote nuevo.
        Lot = lot;
        Status = InboundBinStatus.ReleasedFromCsv;
        ReviewedBy = FromPlcCsv;
        ReviewedAt = now;
    }

    public bool CanBeWeighed => EnteredTheLine(Status);

    /// <summary>
    /// Su fruta entró a la línea: STR lo validó, el operador lo liberó o llegó liberado del CSV del PLC. Uno en revisión
    /// sigue detenido y uno rechazado se sacó: su peso no cuenta en lo que entró de un lote.
    /// </summary>
    public static bool EnteredTheLine(InboundBinStatus status) =>
        status is InboundBinStatus.Validated or InboundBinStatus.Released or InboundBinStatus.ReleasedFromCsv;

    public void Release(Lot lot, string user, DateTimeOffset now)
    {
        EnsurePendingReview();
        Lot = lot;
        Status = InboundBinStatus.Released;
        ReviewedBy = user;
        ReviewedAt = now;
    }

    public void Reject(string user, DateTimeOffset now)
    {
        EnsurePendingReview();
        Status = InboundBinStatus.Rejected;
        ReviewedBy = user;
        ReviewedAt = now;
    }

    /// <summary>
    /// El operador rechazó en el panel un bin que STR había validado: la respuesta de STR no le llegó al PLC y el bin no
    /// entró a la línea (ADR 0023). Queda rechazado y sin lote, como cualquier bin rechazado.
    /// </summary>
    public void RejectAfterValidation(string user, DateTimeOffset now)
    {
        if (Status != InboundBinStatus.Validated)
            throw new InvalidOperationException($"El bin {Id} no está validado (estado {Status}).");
        Lot = null;
        LotId = null;
        Status = InboundBinStatus.Rejected;
        ReviewedBy = user;
        ReviewedAt = now;
    }

    public void SetWeight(decimal netWeightKg, DateTimeOffset at)
    {
        if (!CanBeWeighed)
            throw new InvalidOperationException($"El bin {Id} no se puede pesar en estado {Status}.");
        NetWeightKg = netWeightKg;
        WeighedAt = at;
    }

    /// <summary>
    /// El peso que trae el id de esta lectura. Se acepta en cualquier estado: el PLC dice de qué bin es, así que no hay
    /// riesgo de que caiga en otro, como con la regla del más antiguo. Un bin en revisión guarda su peso y lo conserva
    /// al liberarse; uno rechazado lo guarda sin lote. Un segundo peso no se aplica: sería un repesaje (E5).
    /// </summary>
    public void SetOwnWeight(decimal netWeightKg, DateTimeOffset at)
    {
        if (NetWeightKg is not null)
            throw new InvalidOperationException($"El bin {Id} ya tiene peso.");
        NetWeightKg = netWeightKg;
        WeighedAt = at;
    }

    private void EnsurePendingReview()
    {
        if (Status != InboundBinStatus.PendingReview)
            throw new InvalidOperationException($"El bin {Id} no está en revisión (estado {Status}).");
    }
}
