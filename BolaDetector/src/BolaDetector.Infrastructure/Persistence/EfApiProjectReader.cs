using BolaDetector.Application;
using BolaDetector.Domain;
using Microsoft.EntityFrameworkCore;
namespace BolaDetector.Infrastructure;

public sealed class EfApiProjectReader(BolaDbContext database) : IApiProjectReader
{
    public async Task<IReadOnlyList<ApiProject>> ReadAsync(CancellationToken cancellationToken)
    {
        var rows = await database.Projects.AsNoTracking()
            .Select(project => new { project.ProjectId, project.Name })
            .ToListAsync(cancellationToken);

        return rows.Select(static row => new ApiProject
        {
            Id = new Guid(row.ProjectId, bigEndian: true),
            Name = row.Name
        }).ToArray();
    }
}
