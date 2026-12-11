using BolaDetector.Application;
using Microsoft.EntityFrameworkCore;
using static BolaDetector.Infrastructure.Persistence.PreparedPersistenceInput;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class EfDetectionRunReader(BolaDbContext database) : IDetectionRunReader
{
    public async Task<IReadOnlyList<SubmittedDetectionRun>> ListAsync(string owner, Guid project, DetectionRunQuery query, CancellationToken token)
    {
        var key = Key(project);
        var source = database.Set<DetectionRunEntity>();
        var rows = query.After is { } after
            ? source.FromSqlInterpolated($"""
                SELECT project_id, run_id, configuration_version_no, run_kind, status, created_at, started_at, finished_at
                FROM detection_runs
                WHERE project_id = {key}
                  AND (created_at < {after.CreatedAt}
                       OR (created_at = {after.CreatedAt} AND run_id < {Key(after.RunId)}))
                """)
            : (IQueryable<DetectionRunEntity>)source;
        rows = Owned(rows, owner, key);
        if (query.Status is { } status)
            rows = rows.Where(row => row.Status == status);
        if (query.ConfigurationVersion is { } version)
            rows = rows.Where(row => row.ConfigurationVersionNo == version);

        var page = await Metadata(rows.OrderByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.RunId).Take(query.Limit + 1)).ToListAsync(token);
        return page.Select(row => Summary(project, row)).ToArray();
    }

    public async Task<SubmittedDetectionRun?> FindAsync(string owner, Guid project, Guid run, CancellationToken token)
    {
        var key = Key(run);
        var row = await Metadata(Owned(database.Set<DetectionRunEntity>(), owner, Key(project))
            .Where(item => item.RunId == key)).SingleOrDefaultAsync(token);
        return row is null ? null : Summary(project, row);
    }

    private static IQueryable<DetectionRunEntity> Owned(IQueryable<DetectionRunEntity> rows, string owner, byte[] project)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        return rows.AsNoTracking().Where(row => row.ProjectId == project && row.Project.OwnerUserId == owner &&
            row.RunKind == "managed" && row.ConfigurationVersionNo != null);
    }

    private static IQueryable<RunRow> Metadata(IQueryable<DetectionRunEntity> rows) =>
        rows.Select(row => new RunRow(row.RunId, row.RunKind, row.Status, row.ConfigurationVersionNo!.Value,
            row.DetectionConfigurationVersion!.AuthorizationVersionNo, row.DetectionConfigurationVersion.OpenapiVersionNo,
            row.CreatedAt, row.StartedAt, row.FinishedAt));

    private static SubmittedDetectionRun Summary(Guid project, RunRow row) =>
        new(project, new Guid(row.RunId, bigEndian: true), row.Kind, row.Status, row.Version, row.Model, row.Specification,
            DateTime.SpecifyKind(row.Created, DateTimeKind.Utc), AsUtc(row.Started), AsUtc(row.Finished));

    private static DateTime? AsUtc(DateTime? time) => time is { } value ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : null;

    private sealed record RunRow(byte[] RunId, string Kind, string Status, uint Version, uint Model, uint? Specification,
        DateTime Created, DateTime? Started, DateTime? Finished);
}
