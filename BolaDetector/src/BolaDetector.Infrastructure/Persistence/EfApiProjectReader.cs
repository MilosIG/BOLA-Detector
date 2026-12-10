using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
namespace BolaDetector.Infrastructure;

public sealed class EfApiProjectReader(BolaDbContext database) : IApiProjectReader, IProjectAccessReader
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

    private IQueryable<ProjectEntity> OwnedProjects(string trustedOwnerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedOwnerId);
        return database.Projects.AsNoTracking().Where(project => project.OwnerUserId == trustedOwnerId);
    }
}
