using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class FindingConfiguration : IEntityTypeConfiguration<FindingEntity>
{
    public void Configure(EntityTypeBuilder<FindingEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.RunId, e.ExecutionId, e.FindingId })
            .HasName("PRIMARY");

        entity.ToTable("findings", table =>
        {
            table.HasCheckConstraint("ck_findings_verdict", "CAST(`original_verdict` AS BINARY) IN ('ConfirmedViolation', 'PotentialViolation')");
        });

        entity.HasIndex(e => new { e.ProjectId, e.OriginalVerdict, e.RecordedAt, e.FindingId }, "ix_findings_project_verdict_recorded");

        entity.HasIndex(e => new { e.ProjectId, e.FindingId }, "uq_findings_project_finding").IsUnique();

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
        entity.Property(e => e.ExecutionId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("execution_id");
        entity.Property(e => e.FindingId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("finding_id");
        entity.Property(e => e.OriginalVerdict)
            .HasMaxLength(24)
            .HasColumnType("varchar(24)")
            .HasColumnName("original_verdict")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.RecordedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("recorded_at");

        entity.HasOne(d => d.ScenarioExecution).WithMany(p => p.Findings)
            .HasForeignKey(d => new { d.ProjectId, d.RunId, d.ExecutionId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_findings_execution");
    }
}
