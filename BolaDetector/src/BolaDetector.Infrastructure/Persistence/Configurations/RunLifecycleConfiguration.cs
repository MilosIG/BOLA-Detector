using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class RunLifecycleConfiguration : IEntityTypeConfiguration<RunLifecycleEntity>
{
    public void Configure(EntityTypeBuilder<RunLifecycleEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.RunId, e.LifecycleId })
            .HasName("PRIMARY");

        entity.ToTable("run_lifecycles", table =>
        {
            table.HasCheckConstraint("ck_lifecycles_schema", "`schema_version` > 0");
            table.HasCheckConstraint("ck_lifecycles_cleanup", "`unresolved_cleanup` IS NULL OR `unresolved_cleanup` IN (0, 1)");
            table.HasCheckConstraint("ck_lifecycles_history", "JSON_TYPE(`history`) = 'OBJECT'");
        });

        entity.HasIndex(e => new { e.ProjectId, e.LifecycleId }, "uq_lifecycles_project_lifecycle").IsUnique();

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
        entity.Property(e => e.LifecycleId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("lifecycle_id");
        entity.Property(e => e.ContentSha256)
            .HasMaxLength(32)
            .IsFixedLength()
            .HasColumnType("binary(32)")
            .HasColumnName("content_sha256");
        entity.Property(e => e.CreatedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("created_at");
        entity.Property(e => e.History)
            .HasColumnType("json")
            .HasColumnName("history");
        entity.Property(e => e.SchemaVersion)
            .HasColumnType("smallint unsigned")
            .HasColumnName("schema_version");
        entity.Property(e => e.UnresolvedCleanup)
            .HasColumnType("tinyint unsigned")
            .HasColumnName("unresolved_cleanup");

        entity.HasOne(d => d.DetectionRun).WithMany(p => p.RunLifecycles)
            .HasForeignKey(d => new { d.ProjectId, d.RunId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_lifecycles_run");
    }
}
