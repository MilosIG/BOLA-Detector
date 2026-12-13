namespace BolaDetector.Application;

public enum ExecutionHandoff { Unconfirmed, PreviousExecutionStopped }

public interface IInterruptedRunStore
{
    Task<RunLifecycleResult> MarkIncompleteAsync(Guid project, Guid run, DateTime expectedStartUtc, CancellationToken token);
}

// Trusted administrative entry point only. No startup scan or elapsed-time inference.
public sealed class ReconcileInterruptedRun(IInterruptedRunStore store)
{
    public Task<RunLifecycleResult> ExecuteAsync(Guid project, Guid run, DateTime expectedStartUtc,
        ExecutionHandoff handoff, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (project == Guid.Empty || run == Guid.Empty || expectedStartUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Project, run and original UTC start are required.");
        if (handoff != ExecutionHandoff.PreviousExecutionStopped)
            throw new InvalidOperationException("An exclusive execution handoff is required.");
        return store.MarkIncompleteAsync(project, run, expectedStartUtc, token);
    }
}
