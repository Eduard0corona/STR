using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Str.Api.Status;

namespace Str.Tests;

/// <summary>
/// La tarjeta «Certificado» de la vista Técnico. Un certificado vencido deja a todos sin dashboard (el navegador lo
/// rechaza), así que avisa un mes antes.
/// </summary>
public sealed class CertificateStatusTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("str-cert-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CertificateSnapshot Expiring(DateTimeOffset notAfter) =>
        new("/etc/str/tls/str.crt", notAfter, "CN=str", null);

    [Fact]
    public void Without_https_configured_it_is_off()
    {
        var health = HealthRules.Certificate(null, Now);

        Assert.Equal("certificate", health.Key);
        Assert.Equal("Certificado", health.Name);
        Assert.Equal(HealthState.Off, health.State);
        Assert.Equal("No se usa HTTPS.", health.Message);
    }

    [Fact]
    public void Far_from_expiry_it_is_ok()
    {
        var health = HealthRules.Certificate(Expiring(Now.AddDays(200)), Now);

        Assert.Equal(HealthState.Ok, health.State);
        Assert.Contains("2027-07-05", health.Message);
    }

    [Fact]
    public void Thirty_days_or_less_is_a_warning()
    {
        var health = HealthRules.Certificate(Expiring(Now.AddDays(30)), Now);

        Assert.Equal(HealthState.Warn, health.State);
        Assert.Contains("vence en 30 días", health.Message);
        // La tarjeta lee el archivo, no lo que cargó Kestrel: sin reiniciar, se pondría verde y STR seguiría con el viejo.
        Assert.Contains("reinicia STR", health.Message);
    }

    [Fact]
    public void Thirty_one_days_is_still_ok() =>
        Assert.Equal(HealthState.Ok, HealthRules.Certificate(Expiring(Now.AddDays(31)), Now).State);

    [Fact]
    public void Expired_is_red()
    {
        var health = HealthRules.Certificate(Expiring(Now.AddDays(-1)), Now);

        Assert.Equal(HealthState.Bad, health.State);
        Assert.Contains("venció", health.Message);
        Assert.Contains("reinicia STR", health.Message);
    }

    [Fact]
    public void An_unreadable_file_is_red_with_the_reason()
    {
        var health = HealthRules.Certificate(new CertificateSnapshot("/etc/str/tls/str.crt", null, null, "no existe"), Now);

        Assert.Equal(HealthState.Bad, health.State);
        Assert.Contains("no existe", health.Message);
    }

    [Fact]
    public void Without_a_path_the_monitor_does_not_watch() =>
        Assert.Null(new CertificateMonitor(null).Check());

    [Fact]
    public void The_monitor_reads_a_real_pem()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=str-prueba", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var notAfter = new DateTimeOffset(2028, 12, 17, 0, 0, 0, TimeSpan.Zero);
        using var cert = request.CreateSelfSigned(notAfter.AddDays(-730), notAfter);
        var path = Path.Combine(_dir, "str.crt");
        File.WriteAllText(path, cert.ExportCertificatePem());

        var snapshot = new CertificateMonitor(path).Check();

        Assert.NotNull(snapshot);
        Assert.Null(snapshot.Error);
        Assert.Equal(notAfter, snapshot.NotAfter);
        Assert.Equal("CN=str-prueba", snapshot.Subject);
    }

    [Fact]
    public void A_missing_file_is_reported_not_thrown()
    {
        var snapshot = new CertificateMonitor(Path.Combine(_dir, "no-existe.crt")).Check();

        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot.Error);
        Assert.Null(snapshot.NotAfter);
    }
}
