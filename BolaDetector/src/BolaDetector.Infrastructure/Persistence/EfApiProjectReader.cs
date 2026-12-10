using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
namespace BolaDetector.Infrastructure;

public sealed class EfApiProjectReader(BolaDbContext database) : IApiProjectReader, IProjectAccessReader, IManagedProjectReader
{
    public async Task<IReadOnlyList<ApiProject>> ReadAsync(string trustedOwnerId, CancellationToken cancellationToken)
    {
        var rows = await OwnedProjects(trustedOwnerId)
            .Select(project => new { project.ProjectId, project.Name })
            .ToListAsync(cancellationToken);

        return rows.Select(static row => new ApiProject
        {
            Id = new Guid(row.ProjectId, bigEndian: true),
            Name = row.Name
        }).ToArray();
    }

    public async Task<ProjectAccessMetadata?> FindOwnedAsync(string trustedOwnerId, Guid projectId,
        CancellationToken cancellationToken)
    {
        var key = PreparedPersistenceInput.Key(projectId);
        var row = await OwnedProjects(trustedOwnerId)
            .Where(project => project.ProjectId == key)
            .Select(project => new { project.ProjectId, IsArchived = project.ArchivedAt != null })
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : new(new Guid(row.ProjectId, bigEndian: true), row.IsArchived);
    }

    public async Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string trustedOwnerId, ProjectPageQuery query,
        CancellationToken cancellationToken)
    {
        var rows = OwnedProjects(trustedOwnerId, query.After);
        rows = query.State switch
        {
            ProjectStateFilter.Active => rows.Where(project => project.ArchivedAt == null),
            ProjectStateFilter.Archived => rows.Where(project => project.ArchivedAt != null),
            _ => rows
        };
        var page = await ProjectMetadata(rows.OrderByDescending(project => project.CreatedAt)
            .ThenByDescending(project => project.ProjectId).Take(query.Limit + 1)).ToListAsync(cancellationToken);
        return page.Select(ToDetails).ToArray();
    }

    public async Task<ProjectDetails?> FindDetailsAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken)
    {
        var key = PreparedPersistenceInput.Key(projectId);
        var row = await ProjectMetadata(OwnedProjects(trustedOwnerId).Where(project => project.ProjectId == key))
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : ToDetails(row);
    }

    private IQueryable<ProjectEntity> OwnedProjects(string trustedOwnerId, ProjectPageBoundary? after = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedOwnerId);
        // Keep the UUID tie-breaker in MySQL BINARY(16) order in both the seek and the ORDER BY.
        var rows = after is null
            ? database.Projects
            : database.Projects.FromSqlInterpolated($"""
                SELECT project_id, owner_user_id, name, created_at, archived_at
                FROM projects
                WHERE created_at < {after.CreatedAt}
                   OR (created_at = {after.CreatedAt} AND project_id < {after.Id.ToByteArray(bigEndian: true)})
                """);
        return rows.AsNoTracking().Where(project => project.OwnerUserId == trustedOwnerId);
    }

    private static IQueryable<ProjectRow> ProjectMetadata(IQueryable<ProjectEntity> rows) =>
        rows.Select(project => new ProjectRow(project.ProjectId, project.Name, project.CreatedAt, project.ArchivedAt));

    private static ProjectDetails ToDetails(ProjectRow row) => new(new Guid(row.Id, bigEndian: true), row.Name,
        DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc),
        row.ArchivedAt is { } archived ? DateTime.SpecifyKind(archived, DateTimeKind.Utc) : null);

    private sealed record ProjectRow(byte[] Id, string Name, DateTime CreatedAt, DateTime? ArchivedAt);
}
