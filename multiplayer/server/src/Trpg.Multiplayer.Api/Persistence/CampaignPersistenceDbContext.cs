using Microsoft.EntityFrameworkCore;

namespace Trpg.Multiplayer.Api.Persistence;

internal sealed class SchemaMetadataEntity
{
    public int Id { get; set; }

    public int SchemaVersion { get; set; }

    public string InitializedAtUtc { get; set; } = string.Empty;

    public override string ToString() =>
        $"SchemaMetadataEntity(Id={Id}, SchemaVersion={SchemaVersion})";
}

internal sealed class CampaignCheckpointEntity
{
    public string CampaignId { get; set; } = string.Empty;

    public string RoomId { get; set; } = string.Empty;

    public int SchemaVersion { get; set; }

    public long CheckpointRevision { get; set; }

    public long GameRevision { get; set; }

    public long RoomRevision { get; set; }

    public string? ScenarioId { get; set; }

    public int? ScenarioVersion { get; set; }

    public string? ScenarioSha256 { get; set; }

    public string CreatedAtUtc { get; set; } = string.Empty;

    public string UpdatedAtUtc { get; set; } = string.Empty;

    public byte[] PayloadUtf8 { get; set; } = Array.Empty<byte>();

    public string PayloadSha256 { get; set; } = string.Empty;

    public int PayloadBytes { get; set; }

    public override string ToString() =>
        $"CampaignCheckpointEntity(CampaignId={CampaignId}, CheckpointRevision={CheckpointRevision}, Bytes={PayloadBytes})";
}

internal sealed class CampaignCheckpointRevisionEntity
{
    public string CampaignId { get; set; } = string.Empty;

    public long CheckpointRevision { get; set; }

    public string RoomId { get; set; } = string.Empty;

    public int SchemaVersion { get; set; }

    public long GameRevision { get; set; }

    public long RoomRevision { get; set; }

    public string CreatedAtUtc { get; set; } = string.Empty;

    public string UpdatedAtUtc { get; set; } = string.Empty;

    public byte[] PayloadUtf8 { get; set; } = Array.Empty<byte>();

    public string PayloadSha256 { get; set; } = string.Empty;

    public int PayloadBytes { get; set; }

    public override string ToString() =>
        $"CampaignCheckpointRevisionEntity(CampaignId={CampaignId}, CheckpointRevision={CheckpointRevision}, Bytes={PayloadBytes})";
}

/// <summary>
/// Internal EF Core SQLite context for Phase 4B durable campaign checkpoints.
/// Managed exclusively by <see cref="SqliteCampaignCheckpointRepository"/>.
/// </summary>
internal sealed class CampaignPersistenceDbContext(DbContextOptions<CampaignPersistenceDbContext> options)
    : DbContext(options)
{
    public DbSet<SchemaMetadataEntity> SchemaMetadata => Set<SchemaMetadataEntity>();

    public DbSet<CampaignCheckpointEntity> CampaignCheckpoints => Set<CampaignCheckpointEntity>();

    public DbSet<CampaignCheckpointRevisionEntity> CampaignCheckpointRevisions => Set<CampaignCheckpointRevisionEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SchemaMetadataEntity>(entity =>
        {
            entity.ToTable("persistence_schema_metadata");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(e => e.SchemaVersion).HasColumnName("schema_version").IsRequired();
            entity.Property(e => e.InitializedAtUtc).HasColumnName("initialized_at_utc").IsRequired();
        });

        modelBuilder.Entity<CampaignCheckpointEntity>(entity =>
        {
            entity.ToTable("campaign_checkpoints");
            entity.HasKey(e => e.CampaignId);
            entity.Property(e => e.CampaignId).HasColumnName("campaign_id").IsRequired();
            entity.Property(e => e.RoomId).HasColumnName("room_id").IsRequired();
            entity.Property(e => e.SchemaVersion).HasColumnName("schema_version").IsRequired();
            entity.Property(e => e.CheckpointRevision).HasColumnName("checkpoint_revision").IsRequired();
            entity.Property(e => e.GameRevision).HasColumnName("game_revision").IsRequired();
            entity.Property(e => e.RoomRevision).HasColumnName("room_revision").IsRequired();
            entity.Property(e => e.ScenarioId).HasColumnName("scenario_id");
            entity.Property(e => e.ScenarioVersion).HasColumnName("scenario_version");
            entity.Property(e => e.ScenarioSha256).HasColumnName("scenario_sha256");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
            entity.Property(e => e.PayloadUtf8).HasColumnName("payload_utf8").IsRequired();
            entity.Property(e => e.PayloadSha256).HasColumnName("payload_sha256").IsRequired();
            entity.Property(e => e.PayloadBytes).HasColumnName("payload_bytes").IsRequired();
            entity.HasIndex(e => e.UpdatedAtUtc).HasDatabaseName("ix_campaign_checkpoints_updated_at_utc");
        });

        modelBuilder.Entity<CampaignCheckpointRevisionEntity>(entity =>
        {
            entity.ToTable("campaign_checkpoint_revisions");
            entity.HasKey(e => new { e.CampaignId, e.CheckpointRevision });
            entity.Property(e => e.CampaignId).HasColumnName("campaign_id").IsRequired();
            entity.Property(e => e.CheckpointRevision).HasColumnName("checkpoint_revision").IsRequired();
            entity.Property(e => e.RoomId).HasColumnName("room_id").IsRequired();
            entity.Property(e => e.SchemaVersion).HasColumnName("schema_version").IsRequired();
            entity.Property(e => e.GameRevision).HasColumnName("game_revision").IsRequired();
            entity.Property(e => e.RoomRevision).HasColumnName("room_revision").IsRequired();
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
            entity.Property(e => e.PayloadUtf8).HasColumnName("payload_utf8").IsRequired();
            entity.Property(e => e.PayloadSha256).HasColumnName("payload_sha256").IsRequired();
            entity.Property(e => e.PayloadBytes).HasColumnName("payload_bytes").IsRequired();
            entity.HasOne<CampaignCheckpointEntity>()
                .WithMany()
                .HasForeignKey(e => e.CampaignId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
