namespace Str.Domain.Traceability;

/// <summary>
/// Bin lleno leído y pesado a la salida. PROVISIONAL: el PLC manda la salida del Sizer junto con el código,
/// y el bin se liga con el pack más antiguo sin bin de esa misma salida.
/// </summary>
public sealed class OutboundBin
{
    public long Id { get; set; }
    public Guid PublicId { get; set; } = Guid.NewGuid();
    public string Station { get; set; } = "";
    public string BinCode { get; set; } = "";
    public int OutletId { get; set; }
    public decimal? NetWeightKg { get; set; }
    public DateTimeOffset ReadAt { get; set; }
    public long? PackId { get; set; }
    public Pack? Pack { get; set; }
    public DateTimeOffset? ErpQueuedAt { get; set; }
}
