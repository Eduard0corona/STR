namespace Str.Integrations.Sizer;

public sealed class SizerOptions
{
    public const string SectionName = "Sizer";

    /// <summary>Raíz de la PC del Sizer, por ejemplo http://192.168.1.50:8001/</summary>
    public string BaseUrl { get; set; } = "";

    public const string CallbackPath = "/integrations/sizer/events";

    /// <summary>
    /// Una clave más corta se adivina, o es el marcador «CLAVE» de deploy/str.env.example que nadie cambió: STR rechaza el
    /// callback con ella en lugar de aceptar una clave que está en el repositorio.
    /// </summary>
    public const int MinCallbackKeyLength = 24;

    /// <summary>
    /// URL de STR vista desde la PC del Sizer, con la clave del callback como último tramo:
    /// http://192.168.1.60:5080/integrations/sizer/events/&lt;clave&gt;. La API del Sizer no autentica ni manda headers
    /// propios; la clave en la ruta es lo único que distingue al Sizer de cualquiera en la red (ADR 0025).
    /// </summary>
    public string CallbackUrl { get; set; } = "";

    /// <summary>
    /// La clave del callback, lo que sigue a <see cref="CallbackPath"/> en <see cref="CallbackUrl"/> (puede llevar «/»,
    /// como una de base64), o null si no lleva. Con clave, STR solo acepta el callback en esa ruta.
    /// </summary>
    public string? CallbackKey => ReadCallback().Key;

    /// <summary>
    /// Solo sin <see cref="CallbackUrl"/>, o si termina justo en <see cref="CallbackPath"/>, STR acepta el callback sin
    /// clave. Una URL que no se puede leer no abre esa ruta: quien la escribió cree tener una clave.
    /// </summary>
    public bool AcceptsCallbackWithoutKey => ReadCallback().WithoutKey;

    /// <summary>La URL trae algo que no se puede leer como clave: STR rechaza el callback hasta corregirla.</summary>
    public bool CallbackUrlUnreadable => !AcceptsCallbackWithoutKey && CallbackKey is null;

    private (string? Key, bool WithoutKey) ReadCallback()
    {
        if (string.IsNullOrWhiteSpace(CallbackUrl)) return (null, true);
        if (!Uri.TryCreate(CallbackUrl, UriKind.Absolute, out var url)) return (null, false);
        var path = url.AbsolutePath.TrimEnd('/');
        // El ruteo de ASP.NET Core no distingue mayúsculas en la ruta; la clave sí, porque se compara tal cual.
        if (path.Equals(CallbackPath, StringComparison.OrdinalIgnoreCase)) return (null, true);
        if (!path.StartsWith(CallbackPath + "/", StringComparison.OrdinalIgnoreCase)) return (null, false);
        var key = Uri.UnescapeDataString(path[(CallbackPath.Length + 1)..]);
        return (key.Length == 0 ? null : key, false);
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
    /// Cuántos ids pide cada llamada a GetEvents al recuperar eventos perdidos. Tras una caída larga el hueco se pide en
    /// tramos, cada uno con la pausa mínima entre llamadas, para que ninguna respuesta pase del timeout de 15 s.
    /// </summary>
    public int RecoveryBatchSize { get; set; } = SizerEventRecovery.DefaultBatchSize;

    /// <summary>
    /// Nombres exactos, sin comodines: con comodines el Sizer usa otra numeración de ids
    /// y la clave de idempotencia dejaría de ser estable.
    /// </summary>
    /// La lista va en appsettings.json: un valor por defecto aquí se sumaría al de la configuración.
    public string[] Events { get; set; } = [];
}
