using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class ScenarioExecutionConfiguration : IEntityTypeConfiguration<ScenarioExecutionEntity>
{
    public void Configure(EntityTypeBuilder<ScenarioExecutionEntity> entity)
    {
        entity.HasKey(e => new { e.ProjectId, e.RunId, e.ExecutionId })
            .HasName("PRIMARY");

        entity.ToTable("scenario_executions", table =>
        {
            table.HasCheckConstraint("ck_executions_source",
                """
                CAST(`execution_source` AS BINARY)
                    IN ('ReadExecution', 'OwnerRuntime', 'AuthorizedHttpLifecycle', 'AuthorizedInMemoryLifecycle')
                """);
            table.HasCheckConstraint("ck_executions_status",
                """
                `execution_status` IS NULL
                    OR CAST(`execution_status` AS BINARY) IN ('Pending', 'Running', 'Completed', 'Failed')
                """);
            table.HasCheckConstraint("ck_executions_operation", "`operation` IS NULL OR CAST(`operation` AS BINARY) IN ('Read', 'Write', 'Delete')");
        });

        entity.HasIndex(e => new { e.ProjectId, e.RunId, e.ScenarioId }, "ix_executions_run_scenario");

        entity.HasIndex(e => new { e.ProjectId, e.ExecutionId }, "uq_executions_project_execution").IsUnique();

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
        entity.Property(e => e.ExecutionSource)
            .HasMaxLength(40)
            .HasColumnType("varchar(40)")
            .HasColumnName("execution_source")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.ExecutionStatus)
            .HasMaxLength(24)
            .HasColumnType("varchar(24)")
            .HasColumnName("execution_status")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.Operation)
            .HasMaxLength(8)
            .HasColumnType("varchar(8)")
            .HasColumnName("operation")
            .UseCollation("ascii_bin")
            .HasCharSet("ascii");
        entity.Property(e => e.ResourceId)
            .HasMaxLength(512)
            .HasColumnType("varchar(512)")
            .HasColumnName("resource_id")
            .UseCollation("utf8mb4_bin")
            .HasCharSet("utf8mb4");
        entity.Property(e => e.ResourceType)
            .HasMaxLength(100)
            .HasColumnType("varchar(100)")
            .HasColumnName("resource_type")
            .UseCollation("utf8mb4_bin")
            .HasCharSet("utf8mb4");
        entity.Property(e => e.ScenarioId)
            .HasMaxLength(16)
            .IsFixedLength()
            .HasColumnType("binary(16)")
            .HasColumnName("scenario_id");
        entity.Property(e => e.StartedAt)
            .HasPrecision(6)
            .HasColumnType("datetime(6)")
            .HasColumnName("started_at");

        entity.HasOne(d => d.DetectionRun).WithMany(p => p.ScenarioExecutions)
            .HasForeignKey(d => new { d.ProjectId, d.RunId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_executions_run");
    }
}
