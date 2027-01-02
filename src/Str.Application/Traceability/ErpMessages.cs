namespace Str.Application.Traceability;

/// <summary>Cómo se identifica en el outbox el envío al ERP de un bin de salida.</summary>
public static class ErpMessages
{
    public const string OutboundBinCompleted = "OutboundBinCompleted";

    /// <summary>
    /// El destino mientras no hay ERP (E10): solo escribe en el log de STR. Un mensaje procesado hacia él no llegó a
    /// ningún ERP, así que nunca cuenta como enviado.
    /// </summary>
    public const string LogDestination = "log";

    /// <summary>
    /// La clave viaja al ERP para que reconozca un reenvío. Se arma con el PublicId del bin y no con su código,
    /// porque un mismo código de bin podría volver a usarse (pregunta abierta E6).
    /// </summary>
    public static string KeyFor(Guid outboundBinPublicId) => $"outbound-bin:{outboundBinPublicId}";
}
