using BolaDetector.Application;
using Microsoft.EntityFrameworkCore;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class EfSubmittedRunDiscovery(BolaDbContext database) : ISubmittedRunDiscovery
{
    public async Task<IReadOnlyList<SubmittedRunCandidate>> DiscoverAsync(int take, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(take, ISubmittedRunDiscovery.MaximumBatchSize);
        var rows = await Candidates(database.Set<DetectionRunEntity>().AsNoTracking(), take).ToListAsync(token);
        return rows.Select(row => new SubmittedRunCandidate(row.Owner,
            new Guid(row.Project, bigEndian: true), new Guid(row.Run, bigEndian: true))).ToArray();
    }

    internal static IQueryable<CandidateRow> Candidates(IQueryable<DetectionRunEntity> runs, int take) =>
        runs.Where(row => row.RunKind == "managed" && row.Status == "submitted" &&
                row.StartedAt == null && row.FinishedAt == null &&
                row.ConfigurationVersionNo > 0 && row.Project.ArchivedAt == null)
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.ProjectId).ThenBy(row => row.RunId)
            .Take(take)
            .Select(row => new CandidateRow(row.Project.OwnerUserId, row.ProjectId, row.RunId));

    internal sealed record CandidateRow(string Owner, byte[] Project, byte[] Run);
}
