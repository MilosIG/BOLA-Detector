using BolaDetector.Application;
using Microsoft.EntityFrameworkCore;
using static BolaDetector.Infrastructure.Persistence.PreparedPersistenceInput;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class EfDetectionRunSubmissionStore(IDbContextFactory<BolaDbContext> contexts) : IDetectionRunSubmissionStore
{
    public async Task<DetectionRunSubmissionResult> SubmitAsync(string trustedOwnerId, Guid projectId, uint configurationVersion,
        Guid runId, DateTime createdAt, CancellationToken token)
    {
        var key = Key(projectId);
        await using var context = await contexts.CreateDbContextAsync(token);
        await using var transaction = await ProjectRowLock.BeginAsync(context, token);
        var project = await ProjectRowLock.FindOwnedAsync(context, key, trustedOwnerId, token);
        if (project is null)
            return new(DetectionRunSubmissionStatus.ProjectMissing);
        if (project.ArchivedAt is not null)
            return new(DetectionRunSubmissionStatus.ProjectArchived);

        var configuration = await context.Set<DetectionConfigurationVersionEntity>().AsNoTracking()
            .Where(row => row.ProjectId == key && row.VersionNo == configurationVersion)
            .Select(row => new { row.AuthorizationVersionNo, row.OpenapiVersionNo })
            .SingleOrDefaultAsync(token);
        if (configuration is null)
            return new(DetectionRunSubmissionStatus.ConfigurationMissing);

        var run = new DetectionRunEntity
        {
            ProjectId = key,
            RunId = Key(runId),
            ConfigurationVersionNo = configurationVersion,
            RunKind = "managed",
            Status = "submitted",
            CreatedAt = Utc(createdAt)
        };
        context.Add(run);
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(DetectionRunSubmissionStatus.Created,
            new(projectId, runId, run.RunKind, run.Status, configurationVersion, configuration.AuthorizationVersionNo,
                configuration.OpenapiVersionNo, run.CreatedAt, run.StartedAt, run.FinishedAt));
    }
}
