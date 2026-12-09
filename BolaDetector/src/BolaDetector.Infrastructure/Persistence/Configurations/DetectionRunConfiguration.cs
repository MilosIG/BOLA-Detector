using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class DetectionRunConfiguration : IEntityTypeConfiguration<DetectionRunEntity>
{
    public void Configure(EntityTypeBuilder<DetectionRunEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.RunId })
            .HasName("PRIMARY");

        entity.ToTable("detection_runs", table =>
        {
            table.HasCheckConstraint("ck_runs_kind", "CAST(`run_kind` AS BINARY) IN ('managed', 'historical', 'analysis')");
            table.HasCheckConstraint("ck_runs_status",
                """
                CAST(`status` AS BINARY)
                    IN ('submitted', 'running', 'completed', 'incomplete', 'failed', 'cancelled', 'unknown')
                """);
            table.HasCheckConstraint("ck_runs_managed_status", "CAST(`run_kind` AS BINARY) <> 'managed' OR CAST(`status` AS BINARY) <> 'unknown'");
            table.HasCheckConstraint("ck_runs_chronology",
                """
                (`started_at` IS NULL OR `created_at` <= `started_at`)
                    AND (`finished_at` IS NULL OR `created_at` <= `finished_at`)
                    AND (`started_at` IS NULL OR `finished_at` IS NULL OR `started_at` <= `finished_at`)
                """);
        });

        entity.HasIndex(e => new { e.ProjectId, e.ConfigurationVersionNo }, "ix_runs_project_configuration");

        entity.HasIndex(e => new { e.ProjectId, e.CreatedAt, e.RunId }, "ix_runs_project_created");

        entity.Property(e => e.ProjectId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("project_id");
        entity.Property(e => e.RunId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("run_id");
        entity.Property(e => e.ConfigurationVersionNo)
            .HasColumnType("int unsigned")
            .HasColumnName("configuration_version_no");
        entity.Property(e => e.CreatedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("created_at");
        entity.Property(e => e.FinishedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("finished_at");
        entity.Property(e => e.RunKind)
            .HasMaxLength(24)
            .HasColumnType("varchar(24)")
            .HasColumnName("run_kind")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.StartedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("started_at");
        entity.Property(e => e.Status)
            .HasMaxLength(24)
            .HasColumnType("varchar(24)")
            .HasColumnName("status")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");

        entity.HasOne(d => d.Project).WithMany(p => p.DetectionRuns)
            .HasForeignKey(d => d.ProjectId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_runs_project");

        entity.HasOne(d => d.DetectionConfigurationVersion).WithMany(p => p.DetectionRuns)
            .HasForeignKey(d => new { d.ProjectId, d.ConfigurationVersionNo })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_runs_configuration");
    }
}
