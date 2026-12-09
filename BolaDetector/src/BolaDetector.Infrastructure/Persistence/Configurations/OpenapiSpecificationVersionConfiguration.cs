using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class OpenapiSpecificationVersionConfiguration : IEntityTypeConfiguration<OpenapiSpecificationVersionEntity>
{
    public void Configure(EntityTypeBuilder<OpenapiSpecificationVersionEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.VersionNo })
            .HasName("PRIMARY");

        entity.ToTable("openapi_specification_versions", table =>
        {
            table.HasCheckConstraint("ck_openapi_version", "`version_no` > 0");
            table.HasCheckConstraint("ck_openapi_format", "CAST(`media_type` AS BINARY) IN ('json', 'yaml')");
            table.HasCheckConstraint("ck_openapi_content_size", "OCTET_LENGTH(`content`) BETWEEN 1 AND 1048576");
        });

        entity.HasIndex(e => new { e.ProjectId, e.ContentSha256 }, "uq_openapi_project_digest").IsUnique();

        entity.Property(e => e.ProjectId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("project_id");
        entity.Property(e => e.VersionNo)
            .HasColumnType("int unsigned")
            .HasColumnName("version_no");
        entity.Property(e => e.Content)
            .HasColumnType("mediumblob")
            .HasColumnName("content");
        entity.Property(e => e.ContentSha256)
            .HasMaxLength(32)
            .IsFixedLength()
            .HasColumnType("binary(32)")
            .HasColumnName("content_sha256");
        entity.Property(e => e.CreatedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("created_at");
        entity.Property(e => e.MediaType)
            .HasMaxLength(32)
            .HasColumnType("varchar(32)")
            .HasColumnName("media_type")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");

        entity.HasOne(d => d.Project).WithMany(p => p.OpenapiSpecificationVersions)
            .HasForeignKey(d => d.ProjectId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_openapi_project");
    }
}
