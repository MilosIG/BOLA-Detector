using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class DetectionConfigurationVersionConfiguration : IEntityTypeConfiguration<DetectionConfigurationVersionEntity>
{
    public void Configure(EntityTypeBuilder<DetectionConfigurationVersionEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.VersionNo })
            .HasName("PRIMARY");

        entity.ToTable("detection_configuration_versions", table =>
        {
            table.HasCheckConstraint("ck_configuration_version", "`version_no` > 0");
            table.HasCheckConstraint("ck_configuration_schema", "`schema_version` > 0");
            table.HasCheckConstraint("ck_configuration_object", "JSON_TYPE(`configuration`) = 'OBJECT'");
        });

        entity.HasIndex(e => new { e.ProjectId, e.AuthorizationVersionNo }, "ix_configuration_authorization");

        entity.HasIndex(e => new { e.ProjectId, e.OpenapiVersionNo }, "ix_configuration_openapi");

        entity.HasIndex(e => new { e.ProjectId, e.SchemaVersion, e.ContentSha256 }, "uq_configuration_project_schema_digest").IsUnique();

        entity.Property(e => e.ProjectId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("project_id");
        entity.Property(e => e.VersionNo)
            .HasColumnType("int unsigned")
            .HasColumnName("version_no");
        entity.Property(e => e.AuthorizationVersionNo)
            .HasColumnType("int unsigned")
            .HasColumnName("authorization_version_no");
        entity.Property(e => e.Configuration)
            .HasColumnType("json")
            .HasColumnName("configuration");
        entity.Property(e => e.ContentSha256)
            .HasMaxLength(32)
            .IsFixedLength()
            .HasColumnType("binary(32)")
            .HasColumnName("content_sha256");
        entity.Property(e => e.CreatedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("created_at");
        entity.Property(e => e.OpenapiVersionNo)
            .HasColumnType("int unsigned")
            .HasColumnName("openapi_version_no");
        entity.Property(e => e.SchemaVersion)
            .HasColumnType("smallint unsigned")
            .HasColumnName("schema_version");

        entity.HasOne(d => d.Project).WithMany(p => p.DetectionConfigurationVersions)
            .HasForeignKey(d => d.ProjectId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_configuration_project");

        entity.HasOne(d => d.AuthorizationModelVersion).WithMany(p => p.DetectionConfigurationVersions)
            .HasForeignKey(d => new { d.ProjectId, d.AuthorizationVersionNo })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_configuration_authorization");

        entity.HasOne(d => d.OpenapiSpecificationVersion).WithMany(p => p.DetectionConfigurationVersions)
            .HasForeignKey(d => new { d.ProjectId, d.OpenapiVersionNo })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_configuration_openapi");
    }
}
