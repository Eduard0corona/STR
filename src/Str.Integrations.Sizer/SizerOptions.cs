namespace Str.Integrations.Sizer;

public sealed class SizerOptions
{
    public const string SectionName = "Sizer";

    /// <summary>Raíz de la PC del Sizer, por ejemplo http://192.168.1.50:8001/</summary>
    public string BaseUrl { get; set; } = "";

    public const string CallbackPath = "/integrations/sizer/events";

    /// <summary>
    /// URL de STR vista desde la PC del Sizer, con la clave del callback como último tramo:
    /// http://192.168.1.60:5080/integrations/sizer/events/&lt;clave&gt;. La API del Sizer no autentica ni manda headers
    /// propios; la clave en la ruta es lo único que distingue al Sizer de cualquiera en la red (ADR 0025).
    /// </summary>
    public string CallbackUrl { get; set; } = "";

    /// <summary>
    /// La clave del callback, el tramo después de <see cref="CallbackPath"/> en <see cref="CallbackUrl"/>, o null si no
    /// lleva. Con clave, STR solo acepta el callback en esa ruta; sin ella, acepta la ruta sin clave, como antes.
    /// </summary>
    public string? CallbackKey
    {
        get
        {
            if (!Uri.TryCreate(CallbackUrl, UriKind.Absolute, out var url)) return null;
            var path = url.AbsolutePath.TrimEnd('/');
            if (!path.StartsWith(CallbackPath + "/", StringComparison.Ordinal)) return null;
            var key = Uri.UnescapeDataString(path[(CallbackPath.Length + 1)..]);
            return key.Length == 0 || key.Contains('/') ? null : key;
        }
    }

    /// <summary>Apagado por defecto: suscribirse registra a STR en el Sizer.</summary>
    public bool SubscribeOnStartup { get; set; }

    /// <summary>Cada cuánto se repite la suscripción y la recuperación de eventos perdidos.</summary>
    public int ResubscribeMinutes { get; set; } = 10;

    /// <summary>
    /// Pausa mínima entre el fin de una llamada al Sizer y el inicio de la siguiente. La API del Sizer pide no bajar de
    /// 5 s; STR no arranca con menos (ver <see cref="SizerCallGate"/>).
    /// </summary>
    public int MinSecondsBetweenCalls { get; set; } = 5;

    /// <summary>
    /// Nombres exactos, sin comodines: con comodines el Sizer usa otra numeración de ids
    /// y la clave de idempotencia dejaría de ser estable.
    /// </summary>
    /// La lista va en appsettings.json: un valor por defecto aquí se sumaría al de la configuración.
    public string[] Events { get; set; } = [];
}
