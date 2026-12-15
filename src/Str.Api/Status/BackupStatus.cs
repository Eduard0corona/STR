namespace Str.Api.Status;

/// <summary>Dónde deja sus respaldos str-backup.timer y qué tan viejo puede ser el último (docs/despliegue.md, «Respaldos»).</summary>
public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    /// <summary>Vacío: no se vigila, como en desarrollo. En planta, /var/backups/str.</summary>
    public string Directory { get; set; } = "";

    /// <summary>
    /// El respaldo corre a diario a las 02:30, con hasta 10 min de retraso al azar. 26 h dejan margen para uno que tardó,
    /// y un día sin respaldo se ve en la mañana.
    /// </summary>
    public int MaxAgeHours { get; set; } = 26;
}

/// <summary>Lo que hay en la carpeta de respaldos. Error dice por qué no se pudo leer.</summary>
public sealed record BackupSnapshot(
    string Directory, int Count, string? LastFile, DateTimeOffset? LastAt, long? LastSizeBytes, string? Error);

/// <summary>
/// Mira la carpeta de respaldos. El respaldo lo hace str-backup.timer, no STR, y uno que falla no deja archivo
/// (deploy/backup.sh lo escribe aparte y lo renombra al final): basta con ver la hora del último para saber si se está
/// haciendo. Solo lee nombres, horas y tamaños; nunca abre un respaldo.
/// </summary>
public sealed class BackupMonitor(BackupOptions options)
{
    /// <summary>El nombre final que pone deploy/backup.sh. Los que están a medias empiezan con punto y no cuentan.</summary>
    public const string Pattern = "str-*.dump";

    /// <summary>Null si no se vigila (Backup:Directory vacío).</summary>
    public BackupSnapshot? Check()
    {
        var directory = options.Directory;
        if (string.IsNullOrWhiteSpace(directory)) return null;
        try
        {
            var files = new DirectoryInfo(directory).GetFiles(Pattern, SearchOption.TopDirectoryOnly);
            var last = files.MaxBy(f => f.LastWriteTimeUtc);
            return new BackupSnapshot(
                directory, files.Length, last?.Name,
                last is null ? null : new DateTimeOffset(last.LastWriteTimeUtc, TimeSpan.Zero), last?.Length, null);
        }
        catch (DirectoryNotFoundException)
        {
            return new BackupSnapshot(directory, 0, null, null, null, "la carpeta no existe");
        }
        catch (UnauthorizedAccessException)
        {
            // La carpeta es de postgres: STR la lee solo si su grupo es str (docs/despliegue.md).
            return new BackupSnapshot(directory, 0, null, null, null,
                "STR no tiene permiso para leerla; su grupo tiene que ser str (docs/despliegue.md)");
        }
        catch (IOException ex)
        {
            return new BackupSnapshot(directory, 0, null, null, null, ex.Message);
        }
    }
}
