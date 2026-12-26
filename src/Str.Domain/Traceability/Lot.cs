namespace Str.Domain.Traceability;

public enum LotStatus { Pending, Active, Closed }

/// <summary>
/// Lote esperado o corrido en la línea. PROVISIONAL: el código de lote viaja en el campo Name del lote del Sizer.
/// Estados: Pending (registrado) → Active (corriendo) → Closed (llegó el siguiente lote).
/// </summary>
public sealed class Lot
{
    private Lot() { }

    /// <summary>El mismo tope que el PLC (`lotCode`) y que la columna: un código más largo no es un código de lote.</summary>
    public const int MaxCodeLength = 100;

    public Lot(string code, DateTimeOffset now)
    {
        Code = code.Trim();
        Status = LotStatus.Pending;
        CreatedAt = now;
    }

    public long Id { get; private set; }
    public string Code { get; private set; } = "";
    public LotStatus Status { get; private set; }
    public int? SizerBatchId { get; private set; }
    public Guid? SizerBatchGuid { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ActivatedAt { get; private set; }

    /// <summary>
    /// En qué orden lo activó STR (y, con ActivateBatchesInSizer, le mandó ChangeBatch al Sizer): un consecutivo que da la
    /// base. ActivatedAt no sirve para ordenar: es la hora del PLC, y dos estaciones con relojes distintos, o una
    /// decisión que llega tarde, pueden ir al revés del orden en que el Sizer cambió de lote.
    /// </summary>
    public long? ActivationOrder { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    public void Activate(int? sizerBatchId, DateTimeOffset now, long? activationOrder = null)
    {
        if (Status == LotStatus.Closed)
            throw new InvalidOperationException($"El lote {Code} ya está cerrado.");

        if (Status == LotStatus.Active)
        {
            SizerBatchId ??= sizerBatchId;
            return;
        }

        Status = LotStatus.Active;
        SizerBatchId = sizerBatchId;
        ActivatedAt = now;
        ActivationOrder = activationOrder;
    }

    public void AttachSizerGuid(Guid guid) => SizerBatchGuid ??= guid;

    public void Close(DateTimeOffset now)
    {
        if (Status != LotStatus.Active) return;
        Status = LotStatus.Closed;
        ClosedAt = now;
    }

    /// <summary>Un operador liberó un bin de un lote ya cerrado: el lote vuelve a quedar pendiente.</summary>
    public void Reopen()
    {
        if (Status != LotStatus.Closed) return;
        Status = LotStatus.Pending;
        SizerBatchId = null;
        SizerBatchGuid = null;
        ClosedAt = null;
        ActivationOrder = null;
    }
}
