using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class AuthorizationModelVersionConfiguration : IEntityTypeConfiguration<AuthorizationModelVersionEntity>
{
    public void Configure(EntityTypeBuilder<AuthorizationModelVersionEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.VersionNo })
            .HasName("PRIMARY");

        entity.ToTable("authorization_model_versions", table =>
        {
            table.HasCheckConstraint("ck_authorization_version", "`version_no` > 0");
            table.HasCheckConstraint("ck_authorization_schema", "`schema_version` > 0");
            table.HasCheckConstraint("ck_authorization_object", "JSON_TYPE(`model`) = 'OBJECT'");
        });

        entity.HasIndex(e => new { e.ProjectId, e.SchemaVersion, e.ContentSha256 }, "uq_authorization_project_schema_digest").IsUnique();

        entity.Property(e => e.ProjectId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("project_id");
        entity.Property(e => e.VersionNo)
            .HasColumnType("int unsigned")
            .HasColumnName("version_no");
        entity.Property(e => e.ContentSha256)
            .HasMaxLength(32)
            .IsFixedLength()
            .HasColumnType("binary(32)")
            .HasColumnName("content_sha256");
        entity.Property(e => e.CreatedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("created_at");
        entity.Property(e => e.Model)
            .HasColumnType("json")
            .HasColumnName("model");
        entity.Property(e => e.SchemaVersion)
            .HasColumnType("smallint unsigned")
            .HasColumnName("schema_version");

        entity.HasOne(d => d.Project).WithMany(p => p.AuthorizationModelVersions)
            .HasForeignKey(d => d.ProjectId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_authorization_project");
    }
}
