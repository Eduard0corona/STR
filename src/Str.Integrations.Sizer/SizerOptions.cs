namespace Str.Integrations.Sizer;

public sealed class SizerOptions
{
    public const string SectionName = "Sizer";

    /// <summary>Raíz de la PC del Sizer, por ejemplo http://192.168.1.50:8001/</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>URL de STR vista desde la PC del Sizer, por ejemplo http://192.168.1.60:5080/integrations/sizer/events</summary>
    public string CallbackUrl { get; set; } = "";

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
