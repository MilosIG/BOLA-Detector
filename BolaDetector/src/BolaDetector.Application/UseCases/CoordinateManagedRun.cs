using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed record SubmittedRunCandidate(string Owner, Guid Project, Guid Run);

public interface ISubmittedRunDiscovery
{
    const int MaximumBatchSize = 100;
    Task<IReadOnlyList<SubmittedRunCandidate>> DiscoverAsync(int take, CancellationToken token);
}

// Only an adapter able to attach a durable managed outcome may advertise readiness.
public interface IManagedRunDispatcher
{
    bool IsReady { get; }
    Task DispatchAsync(SubmittedRunCandidate candidate, OfflineRunPlan plan, CancellationToken token);

    // A normal return from the original contract carries no durable outcome receipt.
    async Task<DispatchOutcome> DispatchWithOutcomeAsync(SubmittedRunCandidate candidate, OfflineRunPlan plan, CancellationToken token)
    {
        await DispatchAsync(candidate, plan, token);
        return DispatchOutcome.OutcomeMissing;
    }
}

public interface IManagedRunCoordinator
{
    Task ProcessAsync(SubmittedRunCandidate candidate, CancellationToken token);
}

public enum DispatchOutcome { OutcomeMissing, UserCancellationConfirmed, Interrupted, Failed }
public enum ExecutionCause
{
    Unavailable, PreparationRejected, ClaimRejected, ClaimUncertain, UserCancellationConfirmed,
    HostShutdown, Interrupted, Failed, OutcomeMissing
}
public enum TerminalRecording { NotAttempted, Recorded, Conflict, PersistenceUncertain }
public sealed record ManagedProcessingResult(ExecutionCause Cause, TerminalRecording Recording = TerminalRecording.NotAttempted);

public sealed class CoordinateManagedRun(PrepareManagedDetectionRun preparation, IManagedRunDispatcher? dispatcher,
    TimeProvider clock) : IManagedRunCoordinator
{
    public CoordinateManagedRun(PrepareManagedDetectionRun preparation, IManagedRunDispatcher? dispatcher = null)
        : this(preparation, dispatcher, TimeProvider.System) { }

    public async Task ProcessAsync(SubmittedRunCandidate candidate, CancellationToken token)
    {
        var result = await ProcessWithOutcomeAsync(candidate, token);
        if (result.Recording is TerminalRecording.PersistenceUncertain or TerminalRecording.Conflict ||
            result.Cause == ExecutionCause.ClaimUncertain)
            throw new InvalidOperationException("Managed run state requires verification.");
    }

    public async Task<ManagedProcessingResult> ProcessWithOutcomeAsync(SubmittedRunCandidate candidate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (dispatcher is not { IsReady: true })
            return new(ExecutionCause.Unavailable);

        var result = await preparation.PrepareAndClaimAsync(candidate.Owner, candidate.Project, candidate.Run,
            () => dispatcher.IsReady, token);
        if (result.Execution == ManagedExecutionStatus.ClaimUncertain)
            return new(ExecutionCause.ClaimUncertain);
        if (result.Status != PreparationStatus.Planned || result.Plan is null)
            return new(ExecutionCause.PreparationRejected);
        if (result.Execution == ManagedExecutionStatus.NotClaimed)
            return new(ExecutionCause.Unavailable);
        if (result.Claim != RunLifecycleOutcome.Transitioned || result.Execution != ManagedExecutionStatus.CompletionDeferred)
            return new(ExecutionCause.ClaimRejected);

        var cause = await DispatchAsync(dispatcher, candidate, result.Plan, token);
        // Once execution has stopped, host cancellation must not suppress the terminal write.
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5), clock);
        try
        {
            var lifecycle = preparation.Lifecycle;
            var write = cause == ExecutionCause.UserCancellationConfirmed
                ? await lifecycle.AcknowledgeCancellationAsync(candidate.Project, candidate.Run, cleanup.Token)
                : await lifecycle.FinishAsync(candidate.Project, candidate.Run,
                    cause == ExecutionCause.Failed ? RunTerminalDecision.Failed : RunTerminalDecision.Incomplete, cleanup.Token);
            return new(cause, write.Outcome is RunLifecycleOutcome.Transitioned or RunLifecycleOutcome.Repeated
                ? TerminalRecording.Recorded : TerminalRecording.Conflict);
        }
        catch (Exception)
        {
            return new(cause, TerminalRecording.PersistenceUncertain);
        }
    }

    private static async Task<ExecutionCause> DispatchAsync(IManagedRunDispatcher dispatcher, SubmittedRunCandidate candidate,
        OfflineRunPlan plan, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var outcome = await dispatcher.DispatchWithOutcomeAsync(candidate, plan, token);
            return outcome switch
            {
                DispatchOutcome.UserCancellationConfirmed => ExecutionCause.UserCancellationConfirmed,
                DispatchOutcome.Failed => ExecutionCause.Failed,
                _ when token.IsCancellationRequested => ExecutionCause.HostShutdown,
                DispatchOutcome.Interrupted => ExecutionCause.Interrupted,
                _ => ExecutionCause.OutcomeMissing
            };
        }
        catch (OperationCanceledException)
        {
            return token.IsCancellationRequested ? ExecutionCause.HostShutdown : ExecutionCause.Interrupted;
        }
        catch (Exception)
        {
            return ExecutionCause.Failed;
        }
    }
}
