using BolaDetector.Domain;

namespace BolaDetector.Application;

// The public path grants only an owner-scoped submitted cancellation.
public interface IOwnedRunCancellationStore
{
    Task<RunLifecycleResult> CancelAsync(string owner, Guid project, Guid run, CancellationToken token);
}

public enum CancellationStatus { Cancelled, Missing, Unavailable, Conflict }
public sealed record RunCancellation(CancellationStatus Status, SubmittedDetectionRun? Run = null);

public sealed class CancelDetectionRun(IOwnedRunCancellationStore store, ReadDetectionRuns reader)
{
    public async Task<RunCancellation> ExecuteAsync(string owner, Guid project, Guid run, CancellationToken token)
    {
        ProjectScope.Validate(owner, project, token);
        if (run == Guid.Empty)
            throw new ArgumentException("A run identifier is required.", nameof(run));

        var result = await store.CancelAsync(owner, project, run, token);
        if (result.Outcome == RunLifecycleOutcome.Missing)
            return new(CancellationStatus.Missing);
        if (result.State is { Status: "running" })
            return new(CancellationStatus.Unavailable);
        // A previously acknowledged running cancellation may have a start timestamp.
        if (result.State is not { Kind: "managed", Status: "cancelled" })
            return new(CancellationStatus.Conflict);

        var row = await reader.DetailsAsync(owner, project, run, token);
        if (row is null || row.Kind != "managed" || row.ProjectId != project || row.RunId != run)
            return new(CancellationStatus.Missing);
        return row.Status == "cancelled" && row.FinishedAt.HasValue
            ? new(CancellationStatus.Cancelled, row)
            : new(CancellationStatus.Conflict);
    }
}
