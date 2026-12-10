namespace Str.Integrations.Sizer;

/// <summary>Lo que se puede revisar de la dirección del callback sin llamar al Sizer.</summary>
public static class SizerCallbackAddress
{
    /// <summary>
    /// True si la dirección del callback apunta a esta misma máquina (localhost, 127.0.0.1, ::1) y el Sizer está en otra:
    /// el Sizer se mandaría los eventos a sí mismo. Si el Sizer también está aquí, como un simulador local, sí sirve.
    /// Sin una dirección válida del Sizer no se puede saber, y no se avisa.
    /// </summary>
    public static bool IsLocalWhileSizerIsRemote(string? baseUrl, string? callbackUrl) =>
        Uri.TryCreate(callbackUrl, UriKind.Absolute, out var callback) && callback.IsLoopback
        && Uri.TryCreate(baseUrl, UriKind.Absolute, out var sizer) && !sizer.IsLoopback;
}
