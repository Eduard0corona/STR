namespace Str.Application.Traceability;

/// <summary>Supuestos provisionales de la simulación. Se ajustan cuando la planta responda.</summary>
public sealed class TraceabilityOptions
{
    public const string SectionName = "Traceability";

    /// <summary>Ids de las salidas del Sizer que llenan bins. Vacío = todas.</summary>
    public int[] BinOutletIds { get; set; } = [];

    /// <summary>Si STR activa el lote en el Sizer (ChangeBatch) al validar el primer bin.</summary>
    public bool ActivateBatchesInSizer { get; set; }

    /// <summary>Destino del outbox. ErpMessages.LogDestination es el adaptador de desarrollo.</summary>
    public string ErpDestination { get; set; } = ErpMessages.LogDestination;
}
