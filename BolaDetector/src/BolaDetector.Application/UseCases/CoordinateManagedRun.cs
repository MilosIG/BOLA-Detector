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
}

public interface IManagedRunCoordinator
{
    Task ProcessAsync(SubmittedRunCandidate candidate, CancellationToken token);
}

public sealed class CoordinateManagedRun(PrepareManagedDetectionRun preparation, IManagedRunDispatcher? dispatcher = null)
    : IManagedRunCoordinator
{
    public async Task ProcessAsync(SubmittedRunCandidate candidate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (dispatcher is not { IsReady: true })
            return;

        var result = await preparation.PrepareAndClaimAsync(candidate.Owner, candidate.Project, candidate.Run,
            () => dispatcher.IsReady, token);
        if (result is
            {
                Status: PreparationStatus.Planned, Plan: { } plan,
                Claim: RunLifecycleOutcome.Transitioned, Execution: ManagedExecutionStatus.CompletionDeferred
            })
            await dispatcher.DispatchAsync(candidate, plan, token);
    }
}
