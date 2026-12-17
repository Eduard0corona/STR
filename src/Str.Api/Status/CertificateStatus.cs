using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Str.Api.Status;

/// <summary>Lo que se sabe del certificado HTTPS del servidor. Error dice por qué no se pudo leer.</summary>
public sealed record CertificateSnapshot(string Path, DateTimeOffset? NotAfter, string? Subject, string? Error);

/// <summary>
/// Lee el certificado que usa Kestrel para HTTPS (lo emite deploy/certificados.sh, ADR 0021). Solo lee el certificado
/// público, nunca la llave. Sin ruta configurada (desarrollo), no vigila.
/// </summary>
public sealed class CertificateMonitor(string? certificatePath)
{
    /// <summary>La misma clave que usa Kestrel para el certificado del endpoint HTTPS.</summary>
    public const string PathKey = "Kestrel:Endpoints:Https:Certificate:Path";

    public CertificateSnapshot? Check()
    {
        if (string.IsNullOrWhiteSpace(certificatePath)) return null;
        try
        {
            using var cert = X509Certificate2.CreateFromPem(File.ReadAllText(certificatePath));
            return new CertificateSnapshot(
                certificatePath, new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero), cert.Subject, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
                                       or ArgumentException)
        {
            return new CertificateSnapshot(certificatePath, null, null, ex.Message);
        }
    }
}
