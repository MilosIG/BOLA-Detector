using BolaDetector.Application;
using BolaDetector.Domain;
using Microsoft.EntityFrameworkCore;
using static BolaDetector.Infrastructure.Persistence.PreparedPersistenceInput;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class EfDetectionRunLifecycleStore(IDbContextFactory<BolaDbContext> contexts, TimeProvider clock)
    : IDetectionRunLifecycleStore, IOwnedRunCancellationStore, IInterruptedRunStore
{
    public Task<RunLifecycleResult> ApplyAsync(Guid project, Guid run, ManagedRunDecision decision, CancellationToken token) =>
        ApplyLockedAsync(project, run, decision, null, null, token);

    public Task<RunLifecycleResult> CancelAsync(string owner, Guid project, Guid run, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        return ApplyLockedAsync(project, run, ManagedRunDecision.CancelSubmitted, owner, null, token);
    }

    public Task<RunLifecycleResult> MarkIncompleteAsync(Guid project, Guid run, DateTime expectedStartUtc, CancellationToken token) =>
        ApplyLockedAsync(project, run, ManagedRunDecision.Incomplete, null, expectedStartUtc, token);

    private async Task<RunLifecycleResult> ApplyLockedAsync(Guid project, Guid run, ManagedRunDecision decision,
        string? owner, DateTime? expectedStart, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var projectKey = Key(project);
        var runKey = Key(run);
        await using var context = await contexts.CreateDbContextAsync(token);
        await using var transaction = await ProjectRowLock.BeginAsync(context, token);
        var lockedProject = owner is null
            ? await ProjectRowLock.FindForLifecycleAsync(context, projectKey, token)
            : await ProjectRowLock.FindOwnedAsync(context, projectKey, owner, token);
        if (lockedProject is null || (owner is not null && lockedProject.OwnerUserId != owner))
            return new(RunLifecycleOutcome.Missing);

        var runs = context.Set<DetectionRunEntity>();
        var lockedRows = await runs.FromSqlInterpolated($"""
            SELECT project_id, run_id, configuration_version_no, run_kind, status, created_at, started_at, finished_at
            FROM detection_runs
            WHERE project_id = {projectKey} AND run_id = {runKey} AND run_kind = 'managed'
            FOR UPDATE
            """).AsNoTracking().ToListAsync(token);
        var row = lockedRows.SingleOrDefault();
        if (row?.ConfigurationVersionNo is not { } version || version == 0)
            return new(RunLifecycleOutcome.Missing);

        var current = new ManagedRunState(row.RunKind, row.Status, AsUtc(row.CreatedAt),
            row.StartedAt is { } started ? AsUtc(started) : null, row.FinishedAt is { } finished ? AsUtc(finished) : null);
        // This store has no durable outcome to attest. A new completed state requires a future result writer.
        var transition = expectedStart is { } start
            ? ManagedRunLifecycle.ReconcileInterrupted(current, start, clock.GetUtcNow())
            : ManagedRunLifecycle.Decide(current, decision, lockedProject.ArchivedAt is not null, clock.GetUtcNow());
        if (transition.Outcome != RunLifecycleOutcome.Transitioned)
            return new(transition.Outcome, current, version);

        var next = transition.State;
        var expected = runs.Where(item => item.ProjectId == projectKey && item.RunId == runKey &&
            item.RunKind == "managed" && item.ConfigurationVersionNo == version && item.Status == row.Status);
        var changed = decision == ManagedRunDecision.Claim
            ? await expected.ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, next.Status)
                .SetProperty(item => item.StartedAt, next.StartedAt), token)
            : await expected.ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, next.Status)
                .SetProperty(item => item.FinishedAt, next.FinishedAt), token);
        if (changed != 1)
            return new(RunLifecycleOutcome.StateConflict);

        await transaction.CommitAsync(token);
        return new(RunLifecycleOutcome.Transitioned, next, version);
    }

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
