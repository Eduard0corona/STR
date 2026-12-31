using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Str.Application.Abstractions;
using Str.Infrastructure.Appearance;
using Str.Infrastructure.Audit;
using Str.Infrastructure.Identity;
using Str.Domain.Traceability;

namespace Str.Infrastructure.Persistence;

public sealed class StrDbContext(DbContextOptions<StrDbContext> options)
    // Los usuarios viven en la misma base y la misma cadena de migraciones: el despliegue aplica un solo migraciones.sql.
    : IdentityDbContext<StrUser, IdentityRole<long>, long>(options), IUnitOfWork, IStrDbContext
{
    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<Lot> Lots => Set<Lot>();
    public DbSet<InboundBin> InboundBins => Set<InboundBin>();
    public DbSet<UnlinkedWeight> UnlinkedWeights => Set<UnlinkedWeight>();
    public DbSet<ReceptionDecision> ReceptionDecisions => Set<ReceptionDecision>();
    public DbSet<Pack> Packs => Set<Pack>();
    public DbSet<OutboundBin> OutboundBins => Set<OutboundBin>();
    public DbSet<ServiceRun> ServiceRuns => Set<ServiceRun>();
    public DbSet<InboxRecoveryCursor> InboxRecoveryCursors => Set<InboxRecoveryCursor>();
    public DbSet<RejectedRequestRecord> RejectedRequests => Set<RejectedRequestRecord>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<PlantTheme> PlantTheme => Set<PlantTheme>();

    public const string LotActivationSequence = "lot_activation_order";

    // Una secuencia y no MAX + 1: dos procesos del inbox a la vez nunca toman el mismo número, y uno que hace rollback
    // solo deja un hueco, que no cambia el orden.
    public Task<long> NextLotActivationOrderAsync(CancellationToken ct) =>
        Database.SqlQueryRaw<long>($"SELECT nextval('{LotActivationSequence}') AS \"Value\"").SingleAsync(ct);

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.Entity<StrUser>(e =>
        {
            e.ToTable("users");
            e.Property(x => x.DisplayName).HasMaxLength(StrUser.MaxDisplayName);
            e.Property(x => x.PinHash).HasMaxLength(200);
        });
        b.Entity<IdentityRole<long>>().ToTable("roles");
        b.Entity<IdentityUserRole<long>>().ToTable("user_roles");
        b.Entity<IdentityUserClaim<long>>().ToTable("user_claims");
        b.Entity<IdentityUserLogin<long>>().ToTable("user_logins");
        b.Entity<IdentityUserToken<long>>().ToTable("user_tokens");
        b.Entity<IdentityRoleClaim<long>>().ToTable("role_claims");

        b.Entity<Device>(e =>
        {
            e.ToTable("devices");
            e.Property(x => x.Name).HasMaxLength(Device.MaxName);
            e.Property(x => x.CreatedBy).HasMaxLength(256);
            e.Property(x => x.RevokedBy).HasMaxLength(256);
            // El nombre es como el administrador la reconoce («Recepción 1»): dos pantallas con el mismo nombre no se
            // distinguirían en la lista ni en la bitácora.
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<PlantTheme>(e =>
        {
            // Una sola fila (PlantTheme.OnlyId): la crea la migración y la restricción impide una segunda.
            e.ToTable("plant_theme", t => t.HasCheckConstraint("CK_plant_theme_only_row", $"id = {Appearance.PlantTheme.OnlyId}"));
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Theme).HasMaxLength(Appearance.PlantTheme.MaxTheme);
            e.Property(x => x.ChangedBy).HasMaxLength(256);
            e.HasData(new { Id = Appearance.PlantTheme.OnlyId, Theme = Appearance.PlantTheme.Default });
        });

        b.Entity<AuditEntry>(e =>
        {
            e.ToTable("audit_log");
            e.Property(x => x.UserName).HasMaxLength(256);
            e.Property(x => x.Device).HasMaxLength(100);
            e.Property(x => x.Action).HasMaxLength(100);
            e.Property(x => x.Target).HasMaxLength(200);
            e.Property(x => x.Result).HasMaxLength(20);
            e.Property(x => x.Ip).HasMaxLength(64);
            e.Property(x => x.Detail).HasMaxLength(500);
            e.HasIndex(x => x.At);
            e.HasIndex(x => new { x.UserName, x.At });
            e.HasIndex(x => new { x.Action, x.At });
        });

        b.Entity<InboxMessage>(e =>
        {
            e.ToTable("inbox_messages");
            e.Property(x => x.Source).HasMaxLength(50);
            e.Property(x => x.MessageKey).HasMaxLength(200);
            e.Property(x => x.EventType).HasMaxLength(100);
            // Última defensa contra duplicados de entrada.
            e.HasIndex(x => new { x.Source, x.MessageKey }).IsUnique();
            e.HasIndex(x => x.ProcessedAt);
            e.HasIndex(x => new { x.Source, x.EventType, x.SourceSequence });
            // El estado del dashboard pide el último evento de cada origen cada pocos segundos: sin este índice
            // recorrería todo el inbox, que crece con cada evento.
            e.HasIndex(x => new { x.Source, x.ReceivedAt });
        });

        b.Entity<InboxRecoveryCursor>(e =>
        {
            e.ToTable("inbox_recovery_cursors");
            e.HasKey(x => new { x.Source, x.EventType });
            e.Property(x => x.Source).HasMaxLength(50);
            e.Property(x => x.EventType).HasMaxLength(100);
        });

        b.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox_messages");
            e.Property(x => x.Destination).HasMaxLength(50);
            e.Property(x => x.IdempotencyKey).HasMaxLength(200);
            e.Property(x => x.MessageType).HasMaxLength(100);
            // Última defensa contra envíos duplicados al mismo destino.
            e.HasIndex(x => new { x.Destination, x.IdempotencyKey }).IsUnique();
            e.HasIndex(x => new { x.ProcessedAt, x.NextAttemptAt });
        });

        b.HasSequence<long>(LotActivationSequence);
        b.Entity<Lot>(e =>
        {
            e.ToTable("lots");
            e.Property(x => x.Code).HasMaxLength(Lot.MaxCodeLength);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.SizerBatchId);
        });

        b.Entity<InboundBin>(e =>
        {
            e.ToTable("inbound_bins");
            // 64, como el nombre de estación que acepta el contrato v1 del PLC.
            e.Property(x => x.Station).HasMaxLength(64);
            e.Property(x => x.RequestId).HasMaxLength(64);
            e.Property(x => x.LotCode).HasMaxLength(100);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.NetWeightKg).HasPrecision(12, 3);
            e.HasOne(x => x.Lot).WithMany().HasForeignKey(x => x.LotId);
            e.HasIndex(x => new { x.Station, x.Status });
            // El resumen del día (ADR 0030) busca por fecha en estas tres tablas, que solo crecen.
            e.HasIndex(x => x.ReadAt);
            // Una lectura por id del PLC y estación: un request repetido nunca crea otro bin, aunque el inbox fallara.
            e.HasIndex(x => new { x.Station, x.RequestId }).IsUnique().HasFilter("request_id IS NOT NULL");
        });

        b.Entity<UnlinkedWeight>(e =>
        {
            e.ToTable("unlinked_weights");
            e.Property(x => x.Station).HasMaxLength(64);
            e.Property(x => x.NetWeightKg).HasPrecision(12, 3);
            e.Property(x => x.SourceKey).HasMaxLength(200);
            e.Property(x => x.ReadRequestId).HasMaxLength(64);
            e.Property(x => x.Reason).HasMaxLength(200);
            e.HasOne(x => x.LinkedInboundBin).WithMany().HasForeignKey(x => x.LinkedInboundBinId);
            // Un evento deja a lo más un peso sin lectura.
            e.HasIndex(x => x.SourceKey).IsUnique();
            e.HasIndex(x => new { x.Station, x.ReadRequestId });
            e.HasIndex(x => x.LinkedAt);
        });

        b.Entity<ReceptionDecision>(e =>
        {
            e.ToTable("reception_decisions");
            e.Property(x => x.Station).HasMaxLength(64);
            e.Property(x => x.ReadRequestId).HasMaxLength(64);
            e.Property(x => x.Operator).HasMaxLength(100);
            e.Property(x => x.SourceKey).HasMaxLength(200);
            e.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Note).HasMaxLength(200);
            e.Ignore(x => x.DecidedBy);
            e.HasOne(x => x.InboundBin).WithMany().HasForeignKey(x => x.InboundBinId);
            // Un request del PLC deja a lo más una decisión: el inbox ya lo garantiza, y esta es la última defensa.
            e.HasIndex(x => x.SourceKey).IsUnique();
            // Las que esperan su lectura se buscan por estación y lectura cuando llega.
            e.HasIndex(x => new { x.Station, x.ReadRequestId });
        });

        b.Entity<Pack>(e =>
        {
            e.ToTable("packs");
            e.Property(x => x.SizerBatchGuid).HasMaxLength(64);
            e.Property(x => x.SizerWeightKg).HasPrecision(12, 3);
            e.HasMany(x => x.Lots).WithOne().HasForeignKey(x => x.PackId);
            // Un pack del Sizer se registra una sola vez.
            e.HasIndex(x => new { x.SizerBatchGuid, x.SizerPackId }).IsUnique();
            e.HasIndex(x => x.OutletId);
            e.HasIndex(x => x.ReceivedAt);
        });

        b.Entity<PackLot>(e =>
        {
            e.ToTable("pack_lots");
            e.Property(x => x.WeightKg).HasPrecision(12, 3);
        });

        b.Entity<OutboundBin>(e =>
        {
            e.ToTable("outbound_bins");
            e.Property(x => x.Station).HasMaxLength(50);
            e.Property(x => x.BinCode).HasMaxLength(100);
            e.Property(x => x.NetWeightKg).HasPrecision(12, 3);
            e.HasOne(x => x.Pack).WithOne(p => p.OutboundBin).HasForeignKey<OutboundBin>(x => x.PackId);
            e.HasIndex(x => x.PublicId).IsUnique();
            e.HasIndex(x => x.OutletId);
            e.HasIndex(x => x.ReadAt);
        });

        b.Entity<ServiceRun>(e =>
        {
            e.ToTable("service_runs");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Version).HasMaxLength(200);
            e.HasIndex(x => x.StartedAt);
        });

        b.Entity<RejectedRequestRecord>(e =>
        {
            e.ToTable("rejected_requests");
            e.Property(x => x.Source).HasMaxLength(50);
            e.Property(x => x.Endpoint).HasMaxLength(100);
            // Quien registra recorta la estación y el id a 64 caracteres y el motivo a 300, más «…».
            e.Property(x => x.Station).HasMaxLength(100);
            e.Property(x => x.RequestId).HasMaxLength(100);
            e.Property(x => x.Reason).HasMaxLength(500);
            // Los más recientes de un origen, y el recorte de los viejos.
            e.HasIndex(x => new { x.Source, x.Id });
        });

        // Columnas en snake_case, igual que las consultas SQL directas de inbox y outbox.
        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
                property.SetColumnName(ToSnakeCase(property.Name));
        }
    }

    private static string ToSnakeCase(string name) =>
        Regex.Replace(name, "(?<=[a-z0-9])([A-Z])", "_$1").ToLowerInvariant();
}
