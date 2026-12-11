using BolaDetector.Domain;

namespace BolaDetector.Application;

// Trusted internal capability. Public project authorization does not grant this port to a caller.
public interface IDetectionRunLifecycleStore
{
    Task<RunLifecycleResult> ApplyAsync(Guid project, Guid run, ManagedRunDecision decision, CancellationToken token);
}

public enum RunTerminalDecision { Incomplete, Failed }
public sealed record RunLifecycleResult(RunLifecycleOutcome Outcome, ManagedRunState? State = null, uint? ConfigurationVersion = null);

public sealed class ManageDetectionRunLifecycle(IDetectionRunLifecycleStore store)
{
    public Task<RunLifecycleResult> ClaimAsync(Guid project, Guid run, CancellationToken token) =>
        ApplyAsync(project, run, ManagedRunDecision.Claim, token);

    public Task<RunLifecycleResult> CancelSubmittedAsync(Guid project, Guid run, CancellationToken token) =>
        ApplyAsync(project, run, ManagedRunDecision.CancelSubmitted, token);

    public Task<RunLifecycleResult> AcknowledgeCancellationAsync(Guid project, Guid run, CancellationToken token) =>
        ApplyAsync(project, run, ManagedRunDecision.AcknowledgeCancellation, token);

    public Task<RunLifecycleResult> FinishAsync(Guid project, Guid run, RunTerminalDecision decision, CancellationToken token) =>
        ApplyAsync(project, run, decision switch
        {
            RunTerminalDecision.Incomplete => ManagedRunDecision.Incomplete,
            RunTerminalDecision.Failed => ManagedRunDecision.Fail,
            _ => throw new ArgumentOutOfRangeException(nameof(decision))
        }, token);

    private Task<RunLifecycleResult> ApplyAsync(Guid project, Guid run, ManagedRunDecision decision, CancellationToken token)
    {
        if (project == Guid.Empty || run == Guid.Empty)
            throw new ArgumentException("Project and run identifiers are required.");
        token.ThrowIfCancellationRequested();
        return store.ApplyAsync(project, run, decision, token);
    }
}
