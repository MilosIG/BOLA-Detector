using BolaDetector.Application;
using Microsoft.EntityFrameworkCore;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class EfProjectLifecyclePersistence(IDbContextFactory<BolaDbContext> contexts, TimeProvider clock)
    : IProjectLifecyclePersistence
{
    public Task<ProjectChangeResult> RenameAsync(string trustedOwnerId, Guid projectId, string name, CancellationToken cancellationToken) =>
        ChangeAsync(trustedOwnerId, projectId, project =>
        {
            if (project.ArchivedAt is not null)
            {
                return ProjectChangeStatus.Archived;
            }

            if (string.Equals(project.Name, name, StringComparison.Ordinal))
            {
                return ProjectChangeStatus.Unchanged;
            }

            project.Name = name;
            return ProjectChangeStatus.Updated;
        }, cancellationToken);

    public Task<ProjectChangeResult> ArchiveAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken) =>
        ChangeAsync(trustedOwnerId, projectId, project =>
        {
            if (project.ArchivedAt is not null)
            {
                return ProjectChangeStatus.Unchanged;
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var timestamp = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
            project.ArchivedAt = timestamp >= project.CreatedAt ? timestamp : project.CreatedAt;
            return ProjectChangeStatus.Updated;
        }, cancellationToken);

    public Task<ProjectChangeResult> RestoreAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken) =>
        ChangeAsync(trustedOwnerId, projectId, project =>
        {
            if (project.ArchivedAt is null)
            {
                return ProjectChangeStatus.Unchanged;
            }

            project.ArchivedAt = null;
            return ProjectChangeStatus.Updated;
        }, cancellationToken);

    private async Task<ProjectChangeResult> ChangeAsync(string ownerId, Guid id, Func<ProjectEntity, ProjectChangeStatus> change,
        CancellationToken token)
    {
        var key = PreparedPersistenceInput.Key(id);
        await using var context = await contexts.CreateDbContextAsync(token);
        await using var transaction = await ProjectRowLock.BeginAsync(context, token);
        var project = await ProjectRowLock.FindOwnedAsync(context, key, ownerId, token);
        if (project is null)
        {
            return new(ProjectChangeStatus.Missing);
        }

        // Track the freshly locked row so SaveChanges writes only the changed column.
        context.Attach(project);
        var status = change(project);
        if (status == ProjectChangeStatus.Archived)
        {
            return new(status);
        }

        if (status == ProjectChangeStatus.Updated)
        {
            await context.SaveChangesAsync(token);
        }

        await transaction.CommitAsync(token);
        return new(status, new(id, project.Name, DateTime.SpecifyKind(project.CreatedAt, DateTimeKind.Utc),
            project.ArchivedAt is { } archived ? DateTime.SpecifyKind(archived, DateTimeKind.Utc) : null));
    }
}
