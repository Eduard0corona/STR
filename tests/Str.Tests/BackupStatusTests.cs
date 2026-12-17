using System.Runtime.Versioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Str.Api.Status;
using Str.Infrastructure.Persistence;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>Lo que STR ve de la carpeta de respaldos: solo los respaldos terminados, y el más nuevo.</summary>
public sealed class BackupMonitorTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Directory.CreateTempSubdirectory("str-respaldos-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void File(string name, DateTime writtenUtc, int bytes = 10)
    {
        var path = Path.Combine(_dir, name);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
        System.IO.File.SetLastWriteTimeUtc(path, writtenUtc);
    }

    [Fact]
    public void Without_a_folder_it_is_not_watched() =>
        Assert.Null(new BackupMonitor(new BackupOptions()).Check());

    [Fact]
    public void A_missing_folder_says_so()
    {
        var missing = Path.Combine(_dir, "no-existe");

        var snapshot = new BackupMonitor(new BackupOptions { Directory = missing }).Check();

        Assert.Equal(new BackupSnapshot(missing, 0, null, null, null, "la carpeta no existe"), snapshot);
    }

    // UnixPermissionsFact la salta en Windows; el atributo se lo dice al analizador (CA1416).
    [UnixPermissionsFact]
    [UnsupportedOSPlatform("windows")]
    public void A_folder_that_cannot_be_read_says_its_group_must_be_str()
    {
        // Como queda /var/backups/str si en una instalación existente falta el chgrp str: existe, pero STR no la lista.
        var locked = Directory.CreateDirectory(Path.Combine(_dir, "sin-permiso")).FullName;
        System.IO.File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            var snapshot = new BackupMonitor(new BackupOptions { Directory = locked }).Check();

            Assert.Equal(
                new BackupSnapshot(locked, 0, null, null, null,
                    "STR no tiene permiso para leerla; su grupo tiene que ser str (docs/despliegue.md)"),
                snapshot);
        }
        finally
        {
            // Sin esto, Dispose no podría borrarla.
            System.IO.File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Only_finished_backups_count_and_the_newest_one_is_the_last()
    {
        File("str-20261213-023000.dump", Now.AddDays(-2));
        File("str-20261214-023000.dump", Now.AddHours(-9.5), bytes: 2048);
        // A medias (deploy/backup.sh lo renombra al terminar) y archivos ajenos: aunque sean más nuevos, no cuentan.
        File(".str-20261215-023000.dump.partial", Now.AddMinutes(-5));
        File("notas.txt", Now.AddMinutes(-1));

        var snapshot = new BackupMonitor(new BackupOptions { Directory = _dir }).Check();

        Assert.Equal(
            new BackupSnapshot(_dir, 2, "str-20261214-023000.dump", new DateTimeOffset(Now.AddHours(-9.5)), 2048, null),
            snapshot);
    }

    [Fact]
    public void An_empty_folder_has_no_last_backup()
    {
        var snapshot = new BackupMonitor(new BackupOptions { Directory = _dir }).Check();

        Assert.Equal(new BackupSnapshot(_dir, 0, null, null, null, null), snapshot);
    }
}

/// <summary>Cómo se ve el respaldo en la salud: al día, viejo, sin ninguno, sin poder leer la carpeta o sin vigilar.</summary>
public sealed class BackupHealthTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(26);

    private static BackupSnapshot Last(TimeSpan ago, long bytes = 5 * 1024 * 1024) =>
        new("/var/backups/str", 30, "str-20261215-023000.dump", Now - ago, bytes, null);

    [Fact]
    public void A_recent_backup_is_ok_and_says_which_one()
    {
        var health = HealthRules.Backup(Last(TimeSpan.FromHours(9)), Now, MaxAge);

        Assert.Equal(HealthState.Ok, health.State);
        Assert.Equal("Último respaldo hace 9 h (str-20261215-023000.dump, 5 MB; 30 en la carpeta).", health.Message);
        Assert.Equal(Now.AddHours(-9), health.LastActivityAt);
    }

    [Fact]
    public void A_backup_older_than_the_limit_turns_red_and_says_where_to_look()
    {
        var health = HealthRules.Backup(Last(TimeSpan.FromHours(27)), Now, MaxAge);

        Assert.Equal(HealthState.Bad, health.State);
        Assert.Contains("El último respaldo es de hace 27 h", health.Message);
        Assert.Contains("no hay uno de las últimas 26 h (Backup:MaxAgeHours)", health.Message);
        Assert.Contains("journalctl -u str-backup", health.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(BackupOptions.MaxAgeHoursLimit + 1)]
    [InlineData(int.MaxValue)]
    public void A_max_age_out_of_range_stops_the_start(int hours)
    {
        var error = Assert.Throws<InvalidOperationException>(() => new BackupOptions { MaxAgeHours = hours }.Validate());

        Assert.Contains("Backup:MaxAgeHours tiene que estar entre 1 y 8760 horas", error.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(26)]
    [InlineData(BackupOptions.MaxAgeHoursLimit)]
    public void A_max_age_in_range_is_accepted_and_fits_in_a_time_span(int hours)
    {
        new BackupOptions { MaxAgeHours = hours }.Validate();

        Assert.Equal(HealthState.Ok,
            HealthRules.Backup(Last(TimeSpan.FromHours(1)), Now, TimeSpan.FromHours(hours)).State);
    }

    [Fact]
    public void Right_at_the_limit_it_is_still_ok() =>
        Assert.Equal(HealthState.Ok, HealthRules.Backup(Last(MaxAge), Now, MaxAge).State);

    [Fact]
    public void A_file_a_few_minutes_in_the_future_does_not_give_a_negative_age()
    {
        var health = HealthRules.Backup(Last(TimeSpan.FromMinutes(-3)), Now, MaxAge);

        Assert.Equal(HealthState.Ok, health.State);
        Assert.StartsWith("Último respaldo hace 0 s", health.Message);
    }

    [Fact]
    public void Right_at_the_clock_skew_limit_it_is_still_ok() =>
        Assert.Equal(HealthState.Ok, HealthRules.Backup(Last(-HealthRules.BackupClockSkew), Now, MaxAge).State);

    [Fact]
    public void A_file_dated_well_in_the_future_is_red_and_points_to_the_clock()
    {
        // El reloj estuvo un día adelantado la noche del respaldo: ese archivo taparía cualquier falla posterior.
        var health = HealthRules.Backup(Last(TimeSpan.FromHours(-24)), Now, MaxAge);

        Assert.Equal(HealthState.Bad, health.State);
        Assert.StartsWith("El último respaldo tiene fecha 24 h en el futuro", health.Message);
        Assert.Contains("revisa el reloj del servidor", health.Message);
    }

    [Fact]
    public void No_backup_yet_is_a_warning_with_how_to_make_one()
    {
        var health = HealthRules.Backup(new BackupSnapshot("/var/backups/str", 0, null, null, null, null), Now, MaxAge);

        Assert.Equal(HealthState.Warn, health.State);
        Assert.Contains("sudo systemctl start str-backup.service", health.Message);
    }

    [Fact]
    public void A_folder_that_cannot_be_read_is_red()
    {
        var health = HealthRules.Backup(
            new BackupSnapshot("/var/backups/str", 0, null, null, null, "la carpeta no existe"), Now, MaxAge);

        Assert.Equal(HealthState.Bad, health.State);
        Assert.Equal("No se puede leer /var/backups/str: la carpeta no existe.", health.Message);
    }

    [Fact]
    public void Without_a_folder_it_is_off()
    {
        var health = HealthRules.Backup(null, Now, MaxAge);

        Assert.Equal(HealthState.Off, health.State);
        Assert.Contains("Backup:Directory", health.Message);
    }

    [Theory]
    [InlineData(500, "1 KB")]
    [InlineData(300 * 1024, "300 KB")]
    [InlineData(42L * 1024 * 1024, "42 MB")]
    [InlineData(1536L * 1024 * 1024, "1.5 GB")]
    public void Sizes_read_in_the_nearest_unit(long bytes, string expected) =>
        Assert.Equal(expected, HealthRules.Size(bytes));
}

/// <summary>El aviso del respaldo no depende de la base: tiene que verse justo cuando la base falla.</summary>
public sealed class BackupInSystemStatusTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("str-respaldos-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Without_the_database_an_old_backup_still_turns_red()
    {
        var path = Path.Combine(_dir, "str-20261205-023000.dump");
        await File.WriteAllBytesAsync(path, new byte[10]);
        File.SetLastWriteTimeUtc(path, T0.UtcDateTime.AddHours(-30));
        // Nadie escucha en el puerto 1: la conexión se rechaza de inmediato.
        var options = new DbContextOptionsBuilder<StrDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2").Options;
        await using var db = new StrDbContext(options);

        var response = await SystemStatusTests.Build(
            db, new SizerOptions(), clock: new FakeTimeProvider(T0), backup: new BackupOptions { Directory = _dir });

        Assert.Equal(HealthState.Bad, response.Components.Single(c => c.Key == "database").State);
        var backup = response.Components.Single(c => c.Key == "backup");
        Assert.Equal(HealthState.Bad, backup.State);
        Assert.Contains("hace 30 h", backup.Message);
    }
}

/// <summary>
/// Una prueba de permisos de archivos. Root lee aunque la carpeta no dé permiso, así que como root se salta; el CI corre
/// como usuario normal. En Windows no hay modos de Unix.
/// </summary>
public sealed class UnixPermissionsFactAttribute : FactAttribute
{
    public UnixPermissionsFactAttribute()
    {
        if (OperatingSystem.IsWindows()) Skip = "Usa permisos de Unix.";
        else if (Environment.IsPrivilegedProcess) Skip = "Como root no se puede negar la lectura; corre como usuario normal.";
    }
}
