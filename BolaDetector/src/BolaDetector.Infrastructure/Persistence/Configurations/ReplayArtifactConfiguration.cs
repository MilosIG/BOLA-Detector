using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class ReplayArtifactConfiguration : IEntityTypeConfiguration<ReplayArtifactEntity>
{
    public void Configure(EntityTypeBuilder<ReplayArtifactEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.ArtifactId })
            .HasName("PRIMARY");

        entity.ToTable("replay_artifacts", table =>
        {
            table.HasCheckConstraint("ck_replay_artifacts_version", "`artifact_version` = 1");
            table.HasCheckConstraint("ck_replay_artifacts_size", "OCTET_LENGTH(`canonical_bytes`) BETWEEN 1 AND 1048576");
            table.HasCheckConstraint("ck_replay_artifacts_id_padding", "OCTET_LENGTH(`artifact_id`) = OCTET_LENGTH(RTRIM(`artifact_id`))");
        });

        entity.Property(e => e.ProjectId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("project_id");
        entity.Property(e => e.ArtifactId)
            .HasMaxLength(96)
            .HasColumnType("varchar(96)")
            .HasColumnName("artifact_id")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.ArtifactVersion)
            .HasColumnType("smallint unsigned")
            .HasColumnName("artifact_version");
        entity.Property(e => e.CanonicalBytes)
            .HasColumnType("mediumblob")
            .HasColumnName("canonical_bytes");
        entity.Property(e => e.CreatedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("created_at");
        entity.Property(e => e.PayloadSha256)
            .HasMaxLength(32)
            .IsFixedLength()
            .HasColumnType("binary(32)")
            .HasColumnName("payload_sha256");

        entity.HasOne(d => d.Project).WithMany(p => p.ReplayArtifacts)
            .HasForeignKey(d => d.ProjectId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_replay_artifacts_project");
    }
}
