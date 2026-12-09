using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class ReportReplayResultConfiguration : IEntityTypeConfiguration<ReportReplayResultEntity>
{
    public void Configure(EntityTypeBuilder<ReportReplayResultEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.RunId, e.ReportId, e.ResultNo })
            .HasName("PRIMARY");

        entity.ToTable("report_replay_results", table =>
        {
            table.HasCheckConstraint("ck_replay_results_ordinal", "`result_no` > 0");
            table.HasCheckConstraint("ck_replay_results_original_pair", "(`original_entry_kind` IS NULL) = (`original_entry_no` IS NULL)");
            table.HasCheckConstraint("ck_replay_results_original_artifact", "`original_entry_kind` IS NULL OR `artifact_id` IS NOT NULL");
            table.HasCheckConstraint("ck_replay_results_tokens",
                """
                (`artifact_id` IS NULL OR OCTET_LENGTH(`artifact_id`) = OCTET_LENGTH(RTRIM(`artifact_id`)))
                    AND (`original_entry_kind` IS NULL OR CAST(`original_entry_kind` AS BINARY) IN ('assessment', 'verification'))
                    AND (`original_verdict` IS NULL OR CAST(`original_verdict` AS BINARY)
                        IN ('NoViolationObserved', 'PotentialViolation', 'ConfirmedViolation', 'LimitedVerification'))
                    AND (`calculated_verdict` IS NULL OR CAST(`calculated_verdict` AS BINARY)
                        IN ('NoViolationObserved', 'PotentialViolation', 'ConfirmedViolation', 'LimitedVerification'))
                """);
            table.HasCheckConstraint("ck_replay_results_outcome",
                """
                `outcome` IS NOT NULL AND (
                        (CAST(`outcome` AS BINARY) = 'Match'
                            AND `artifact_id` IS NOT NULL AND `original_verdict` IS NOT NULL AND `calculated_verdict` IS NOT NULL
                            AND CAST(`original_verdict` AS BINARY) = CAST(`calculated_verdict` AS BINARY))
                        OR (CAST(`outcome` AS BINARY) = 'Mismatch'
                            AND `artifact_id` IS NOT NULL AND `original_verdict` IS NOT NULL AND `calculated_verdict` IS NOT NULL
                            AND CAST(`original_verdict` AS BINARY) <> CAST(`calculated_verdict` AS BINARY))
                        OR (CAST(`outcome` AS BINARY) = 'Unavailable'
                            AND `artifact_id` IS NOT NULL AND `original_verdict` IS NOT NULL AND `calculated_verdict` IS NULL)
                        OR (CAST(`outcome` AS BINARY) = 'InvalidInput'
                            AND `artifact_id` IS NULL AND `original_entry_kind` IS NULL AND `original_entry_no` IS NULL
                            AND `original_verdict` IS NULL AND `calculated_verdict` IS NULL)
                    )
                """);
        });

        entity.HasIndex(e => new { e.ProjectId, e.ArtifactId }, "ix_replay_results_artifact");

        entity.HasIndex(e => new { e.ProjectId, e.RunId, e.ReportId, e.OriginalEntryKind, e.OriginalEntryNo }, "ix_replay_results_original");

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
        entity.Property(e => e.ResultNo)
            .HasColumnType("int unsigned")
            .HasColumnName("result_no");
        entity.Property(e => e.ArtifactId)
            .HasMaxLength(96)
            .HasColumnType("varchar(96)")
            .HasColumnName("artifact_id")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.CalculatedVerdict)
            .HasMaxLength(24)
            .HasColumnType("varchar(24)")
            .HasColumnName("calculated_verdict")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.Details)
            .HasColumnType("json")
            .HasColumnName("details");
        entity.Property(e => e.OriginalEntryKind)
            .HasMaxLength(16)
            .HasColumnType("varchar(16)")
            .HasColumnName("original_entry_kind")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.OriginalEntryNo)
            .HasColumnType("int unsigned")
            .HasColumnName("original_entry_no");
        entity.Property(e => e.OriginalVerdict)
            .HasMaxLength(24)
            .HasColumnType("varchar(24)")
            .HasColumnName("original_verdict")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.Outcome)
            .HasMaxLength(16)
            .HasColumnType("varchar(16)")
            .HasColumnName("outcome")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");

        entity.HasOne(d => d.ReplayArtifact).WithMany(p => p.ReportReplayResults)
            .HasForeignKey(d => new { d.ProjectId, d.ArtifactId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_replay_results_artifact");

        entity.HasOne(d => d.DetectionReport).WithMany(p => p.ReportReplayResults)
            .HasForeignKey(d => new { d.ProjectId, d.RunId, d.ReportId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_replay_results_report");

        entity.HasOne(d => d.ReportAssessment).WithMany(p => p.ReportReplayResults)
            .HasForeignKey(d => new { d.ProjectId, d.RunId, d.ReportId, d.OriginalEntryKind, d.OriginalEntryNo })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_replay_results_original");
    }
}
