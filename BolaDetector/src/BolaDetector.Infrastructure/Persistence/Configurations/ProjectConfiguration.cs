using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<ProjectEntity>
{
    public void Configure(EntityTypeBuilder<ProjectEntity> entity)
    {
        entity.HasKey(e => e.ProjectId).HasName("PRIMARY");

        entity.ToTable("projects", table =>
        {
            table.HasCheckConstraint("ck_projects_name", "REGEXP_LIKE(`name`, '[^[:space:]]')");
            table.HasCheckConstraint("ck_projects_archive_time", "`archived_at` IS NULL OR `archived_at` >= `created_at`");
        });

        entity.HasIndex(e => new { e.OwnerUserId, e.ArchivedAt, e.CreatedAt, e.ProjectId }, "ix_projects_owner_archive_created");

        entity.Property(e => e.ProjectId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("project_id");
        entity.Property(e => e.ArchivedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("archived_at");
        entity.Property(e => e.CreatedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("created_at");
        entity.Property(e => e.Name)
            .HasMaxLength(160)
            .HasColumnType("varchar(160)")
            .HasColumnName("name");
        entity.Property(e => e.OwnerUserId).HasMaxLength(255)
            .HasCharSet("utf8mb4")
            .UseCollation("utf8mb4_0900_ai_ci")
            .HasColumnType("varchar(255)")
            .HasColumnName("owner_user_id");

        entity.HasOne<IdentityUser>().WithMany()
            .HasForeignKey(e => e.OwnerUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_projects_owner");
    }
}
