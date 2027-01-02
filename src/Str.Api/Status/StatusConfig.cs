using Npgsql;
using Str.Application.Traceability;
using Str.Infrastructure.Monitoring;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Api.Status;

public sealed record ConfigItem(string Key, string Label, string Value);

public sealed record ConfigSection(string Title, IReadOnlyList<ConfigItem> Items);

/// <summary>
/// La configuración con la que corre STR, para verla en el dashboard sin entrar al servidor. Es de solo lectura y
/// nunca incluye secretos: de la cadena de conexión solo salen el servidor y la base, sin usuario ni contraseña, y de
/// las URLs se quita cualquier usuario o contraseña. El dashboard no tiene usuarios todavía (E3): lo ve quien llegue.
/// </summary>
public static class StatusConfig
{
    public static IReadOnlyList<ConfigSection> Build(
        SizerOptions sizer, PlcOptions plc, TraceabilityOptions trace, BackupOptions backup, IConfiguration config,
        IHostEnvironment env)
    {
        var (server, database) = Database(config.GetConnectionString("Str"));
        var webRoot = config[DashboardFiles.RootKey];
        // En planta escucha en los endpoints de Kestrel (HTTPS para personas y HTTP para integraciones, ADR 0021); en
        // desarrollo, en Urls o la dirección por omisión. La llave del certificado no se muestra, solo el certificado.
        var endpoints = config.GetSection("Kestrel:Endpoints").GetChildren()
            .Select(e => e["Url"]).Where(u => !string.IsNullOrWhiteSpace(u))
            // Primero la de las personas: la configuración las entrega ordenadas por nombre (Http antes que Https).
            .OrderByDescending(u => u!.StartsWith("https:", StringComparison.OrdinalIgnoreCase)).ToList();
        var listen = endpoints.Count > 0 ? string.Join(", ", endpoints) : config["Urls"];
        var certificate = config[CertificateMonitor.PathKey];

        return
        [
            new("Sizer",
            [
                new("Sizer:BaseUrl", "Dirección del Sizer", SafeUrl(sizer.BaseUrl)),
                new("Sizer:CallbackUrl", "Dirección de STR vista desde el Sizer", SafeCallbackUrl(sizer.CallbackUrl)),
                new("Sizer:CallbackUrl (clave)", "Clave del callback",
                    sizer.CallbackUrlUnreadable
                        ? "no se pudo leer de la URL: STR rechaza el callback hasta corregir Sizer:CallbackUrl"
                        : CallbackKeyState(sizer.CallbackKey)),
                new("Sizer:SubscribeOnStartup", "Suscribirse al arrancar", YesNo(sizer.SubscribeOnStartup)),
                new("Sizer:Events", "Eventos", sizer.Events.Length == 0 ? "ninguno" : string.Join(", ", sizer.Events.Distinct())),
                new("Sizer:ResubscribeMinutes", "Repetir la suscripción cada", $"{sizer.ResubscribeMinutes} min"),
                new("Sizer:RecoveryBatchSize", "Ids por llamada al recuperar", $"{sizer.RecoveryBatchSize}"),
                new("Sizer:MinSecondsBetweenCalls", "Pausa mínima entre llamadas", $"{sizer.MinSecondsBetweenCalls} s"),
            ]),
            new("PLC",
            [
                new("Plc:HeartbeatTimeoutSeconds", "Sin comunicación si no llega latido en", $"{plc.HeartbeatTimeoutSeconds} s"),
                new("Plc:Stations", "Estaciones que pueden mandar latido",
                    plc.Stations.Length == 0
                        ? $"cualquiera, hasta {PlcConnectionStatus.MaxStations}: configúralas en planta"
                        : string.Join(", ", plc.Stations)),
            ]),
            new("Trazabilidad",
            [
                new("Traceability:ActivateBatchesInSizer", "Activar lotes en el Sizer", YesNo(trace.ActivateBatchesInSizer)),
                new("Traceability:BinOutletIds", "Salidas que llenan bins",
                    trace.BinOutletIds.Length == 0 ? "todas" : string.Join(", ", trace.BinOutletIds)),
                new("Traceability:ErpDestination", "Destino del ERP", trace.ErpDestination),
            ]),
            new("Respaldo",
            [
                new("Backup:Directory", "Carpeta de respaldos",
                    string.IsNullOrWhiteSpace(backup.Directory) ? "sin configurar: no se vigila" : backup.Directory),
                new("Backup:MaxAgeHours", "En rojo si el último tiene más de", $"{backup.MaxAgeHours} h"),
            ]),
            new("Base de datos",
            [
                new("ConnectionStrings:Str", "Servidor", server),
                new("ConnectionStrings:Str", "Base", database),
            ]),
            new("Servidor",
            [
                new(ThemeEndpoints.PlantNameKey, "Nombre de la planta",
                    string.IsNullOrWhiteSpace(config[ThemeEndpoints.PlantNameKey]) ? "sin configurar" : config[ThemeEndpoints.PlantNameKey]!.Trim()),
                new("ASPNETCORE_ENVIRONMENT", "Entorno", env.EnvironmentName),
                new(endpoints.Count > 0 ? "Kestrel:Endpoints" : "Urls", "Escucha en",
                    string.IsNullOrWhiteSpace(listen) ? "la dirección por omisión" : listen),
                new(CertificateMonitor.PathKey, "Certificado HTTPS",
                    string.IsNullOrWhiteSpace(certificate) ? "sin HTTPS" : certificate),
                new(DashboardFiles.RootKey, "Dashboard compilado",
                    string.IsNullOrWhiteSpace(webRoot) ? "sin configurar: lo sirve Vite (desarrollo)" : webRoot),
                new("", "Versión", AppVersion.Current),
            ]),
        ];
    }

    private static string YesNo(bool value) => value ? "sí" : "no";

    /// <summary>La URL sin usuario ni contraseña. Si no es una URL válida, no se muestra su texto.</summary>
    /// <summary>
    /// La URL del callback sin la clave: «…/integrations/sizer/events/****». La clave no sale en la vista Técnico, en el
    /// diagnóstico ni en el log; quien la tiene puede meter eventos falsos al inbox.
    /// </summary>
    /// <summary>Si el callback lleva clave, sin decir cuál. Una corta se adivina; 24 caracteres son el mínimo razonable.</summary>
    public static string CallbackKeyState(string? key) =>
        key is null ? "sin clave: cualquiera en la red puede mandar eventos del Sizer"
        : key.Length < SizerOptions.MinCallbackKeyLength
            ? $"corta ({key.Length} caracteres; usa al menos {SizerOptions.MinCallbackKeyLength}): STR rechaza el callback"
        : "configurada";

    public static string SafeCallbackUrl(string url)
    {
        // Una URL que no se pudo leer (una ruta mal escrita) puede traer la clave igual: quien la corrige suele dejar la
        // misma. Solo se muestra a dónde apunta.
        if (new SizerOptions { CallbackUrl = url }.CallbackUrlUnreadable && Uri.TryCreate(url, UriKind.Absolute, out var unreadable))
            return unreadable.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + "/****";
        var safe = SafeUrl(url);
        var at = safe.IndexOf(SizerOptions.CallbackPath + "/", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? safe : safe[..(at + SizerOptions.CallbackPath.Length + 1)] + "****";
    }

    public static string SafeUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "sin configurar";
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.UserInfo, UriFormat.UriEscaped)
            : "no es una URL válida";
    }

    private static (string Server, string Database) Database(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return ("sin configurar", "sin configurar");
        try
        {
            var b = new NpgsqlConnectionStringBuilder(connectionString);
            return ($"{b.Host}:{b.Port}", b.Database ?? "sin configurar");
        }
        catch (ArgumentException)
        {
            return ("no se pudo leer", "no se pudo leer");
        }
    }
}
