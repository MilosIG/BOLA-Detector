using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class ReportAssessmentConfiguration : IEntityTypeConfiguration<ReportAssessmentEntity>
{
    public void Configure(EntityTypeBuilder<ReportAssessmentEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.RunId, e.ReportId, e.EntryKind, e.EntryNo })
            .HasName("PRIMARY");

        entity.ToTable("report_assessments", table =>
        {
            table.HasCheckConstraint("ck_assessments_kind", "CAST(`entry_kind` AS BINARY) IN ('assessment', 'verification')");
            table.HasCheckConstraint("ck_assessments_ordinal", "`entry_no` > 0");
            table.HasCheckConstraint("ck_assessments_expected", "`expected_allowed` IS NULL OR `expected_allowed` IN (0, 1)");
            table.HasCheckConstraint("ck_assessments_verdict",
                """
                `verdict` IS NULL OR CAST(`verdict` AS BINARY)
                    IN ('ConfirmedViolation', 'PotentialViolation', 'LimitedVerification', 'NoViolationObserved')
                """);
            table.HasCheckConstraint("ck_assessments_evidence_status",
                """
                CAST(`evidence_status` AS BINARY)
                    IN ('sufficient', 'insufficient', 'unknown', 'policy_only')
                """);
            table.HasCheckConstraint("ck_assessments_policy_verdict", "CAST(`evidence_status` AS BINARY) <> 'policy_only' OR `verdict` IS NULL");
        });

        entity.HasIndex(e => new { e.ProjectId, e.RunId, e.ExecutionId, e.FindingId }, "ix_assessments_finding");

        entity.HasIndex(e => new { e.ProjectId, e.RunId, e.LifecycleId }, "ix_assessments_lifecycle");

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
        entity.Property(e => e.ReportId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("report_id");
        entity.Property(e => e.EntryKind)
            .HasMaxLength(16)
            .HasColumnType("varchar(16)")
            .HasColumnName("entry_kind")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.EntryNo)
            .HasColumnType("int unsigned")
            .HasColumnName("entry_no");
        entity.Property(e => e.Evidence)
            .HasColumnType("json")
            .HasColumnName("evidence");
        entity.Property(e => e.EvidenceStatus)
            .HasMaxLength(20)
            .HasColumnType("varchar(20)")
            .HasColumnName("evidence_status")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.ExecutionId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("execution_id");
        entity.Property(e => e.ExpectedAllowed)
            .HasColumnType("tinyint unsigned")
            .HasColumnName("expected_allowed");
        entity.Property(e => e.FindingId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("finding_id");
        entity.Property(e => e.LifecycleId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("lifecycle_id");
        entity.Property(e => e.Operation)
            .HasMaxLength(8)
            .HasColumnType("varchar(8)")
            .HasColumnName("operation")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.Source)
            .HasMaxLength(40)
            .HasColumnType("varchar(40)")
            .HasColumnName("source")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.SourceAssessmentId)
            .HasMaxLength(255)
            .HasColumnType("varchar(255)")
            .HasColumnName("source_assessment_id")
            .UseCollation("utf8mb4_bin")
            .HasCharSet("utf8mb4");
        entity.Property(e => e.Verdict)
            .HasMaxLength(24)
            .HasColumnType("varchar(24)")
            .HasColumnName("verdict")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");

        entity.HasOne(d => d.ScenarioExecution).WithMany(p => p.ReportAssessments)
            .HasForeignKey(d => new { d.ProjectId, d.RunId, d.ExecutionId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assessments_execution");

        entity.HasOne(d => d.RunLifecycle).WithMany(p => p.ReportAssessments)
            .HasForeignKey(d => new { d.ProjectId, d.RunId, d.LifecycleId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assessments_lifecycle");

        entity.HasOne(d => d.DetectionReport).WithMany(p => p.ReportAssessments)
            .HasForeignKey(d => new { d.ProjectId, d.RunId, d.ReportId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assessments_report");

        entity.HasOne(d => d.Finding).WithMany(p => p.ReportAssessments)
            .HasForeignKey(d => new { d.ProjectId, d.RunId, d.ExecutionId, d.FindingId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assessments_finding");
    }
}
