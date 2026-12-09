using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class DetectionReportConfiguration : IEntityTypeConfiguration<DetectionReportEntity>
{
    public void Configure(EntityTypeBuilder<DetectionReportEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.RunId, e.ReportId })
            .HasName("PRIMARY");

        entity.ToTable("detection_reports", table =>
        {
            table.HasCheckConstraint("ck_reports_schema", "`schema_version` > 0");
            table.HasCheckConstraint("ck_reports_object", "JSON_TYPE(`report`) = 'OBJECT'");
            table.HasCheckConstraint("ck_reports_ingestion_key_padding", "OCTET_LENGTH(`ingestion_key`) = OCTET_LENGTH(RTRIM(`ingestion_key`))");
        });

        entity.HasIndex(e => new { e.ProjectId, e.RunId, e.CreatedAt, e.ReportId }, "ix_reports_run_created");

        entity.HasIndex(e => new { e.ProjectId, e.IngestionKey }, "uq_reports_project_ingestion_key").IsUnique();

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
        entity.Property(e => e.CreatedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("created_at");
        entity.Property(e => e.IngestionKey)
            .HasMaxLength(128)
            .HasColumnType("varchar(128)")
            .HasColumnName("ingestion_key")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.Report)
            .HasColumnType("json")
            .HasColumnName("report");
        entity.Property(e => e.RequestSha256)
            .HasMaxLength(32)
            .IsFixedLength()
            .HasColumnType("binary(32)")
            .HasColumnName("request_sha256");
        entity.Property(e => e.SchemaVersion)
            .HasColumnType("smallint unsigned")
            .HasColumnName("schema_version");
        entity.Property(e => e.SourceReportId)
            .HasMaxLength(255)
            .HasColumnType("varchar(255)")
            .HasColumnName("source_report_id")
            .UseCollation("utf8mb4_bin")
            .HasCharSet("utf8mb4");

        entity.HasOne(d => d.DetectionRun).WithMany(p => p.DetectionReports)
            .HasForeignKey(d => new { d.ProjectId, d.RunId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_reports_run");
    }
}
