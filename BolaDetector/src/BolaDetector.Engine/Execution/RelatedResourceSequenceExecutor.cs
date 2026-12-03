using BolaDetector.Application;

namespace BolaDetector.Engine;

public sealed class RelatedResourceSequenceExecutor(IRelatedResourceSessionFactory sessions) : ILiveRelatedResourceSequenceExecutor
{
    public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(sequence, null, cancellationToken);

    public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence,
        Func<RelatedResourceResult, CancellationToken, Task> observeBeforeCleanup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(observeBeforeCleanup);
        return ExecuteCoreAsync(sequence, observeBeforeCleanup, cancellationToken);
    }

    private async Task<RelatedResourceResult> ExecuteCoreAsync(RelatedResourceSequence sequence,
        Func<RelatedResourceResult, CancellationToken, Task>? observeBeforeCleanup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        var plan = new RelatedResourcePlan(sequence);
        var session = sessions.Open();
        var registry = new RelatedResourceRegistry(sequence, session);
        string? failure = null;
        try
        {
            foreach (var step in sequence.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resource = registry[step.Resource];
                var error = await ExecuteStepAsync(step, resource, plan, registry, session, cancellationToken);
                var outcome = step.Operation is RelatedResourceOperation.Update or RelatedResourceOperation.Delete
                    ? "Acknowledged" : "Succeeded";
                registry.Record(resource, step.Operation.ToString(), error ?? outcome);
                if (error is not null)
                {
                    failure = error;
                    break;
                }
            }

            if (failure is null && observeBeforeCleanup is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await observeBeforeCleanup(registry.Snapshot(null, false), cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            failure = "Cancelled";
        }
        finally
        {
            await RelatedResourceCleanup.RunAsync(plan, registry, session);
        }

        return registry.Snapshot(failure, cancellationToken.IsCancellationRequested);
    }

    private static async Task<string?> ExecuteStepAsync(RelatedResourceStep step, RelatedResourceRegistry.Entry resource,
        RelatedResourcePlan plan, RelatedResourceRegistry registry, IRelatedResourceSession session, CancellationToken token)
    {
        switch (step.Operation)
        {
            case RelatedResourceOperation.Create:
                if (plan.Prerequisites(step.Resource).Any(id => registry[id].Cleanup != ResourceCleanupStatus.Required))
                    return "ResourceUnavailable";

                var parent = plan.Parent(step.Resource);
                resource.ExpectedValue = step.Value!.Value;
                resource.Intent = new(resource.Key, resource.Definition.Type,
                    parent is null ? null : registry[parent].Identity, resource.ExpectedValue);
                resource.Cleanup = ResourceCleanupStatus.UnresolvedCreation;
                var creation = await RelatedResourceTransport.TryAsync(() => session.CreateAsync(resource.Intent, token), token,
                    new RelatedCreation(RelatedCreationOutcome.Unconfirmed));
                if (registry.Bind(resource, creation, recovered: false))
                    return null;
                if (creation.Outcome == RelatedCreationOutcome.Rejected)
                {
                    resource.Cleanup = ResourceCleanupStatus.NotRequired;
                    return "CreateRejected";
                }
                return "CreateUnconfirmed";

            case RelatedResourceOperation.Update:
                resource.ExpectedValue = step.Value!.Value;
                return await RelatedResourceTransport.TryAsync(() => session.UpdateAsync(resource.Identity!, resource.ExpectedValue, token),
                    token, false) ? null : "UpdateUnconfirmed";

            case RelatedResourceOperation.Delete:
                resource.DeletionAcknowledged = await RelatedResourceTransport.TryAsync(
                    () => session.DeleteAsync(resource.Identity!, token), token, false);
                return resource.DeletionAcknowledged ? null : "DeleteUnconfirmed";

            default:
                var comparison = await RelatedResourceTransport.ObserveAsync(registry, resource, session, token);
                var verified = step.Operation == RelatedResourceOperation.VerifyAbsent
                    ? comparison == ResourceComparison.Absent
                    : comparison is ResourceComparison.Initial or ResourceComparison.Unchanged or ResourceComparison.Modified;
                return verified ? null : step.Operation == RelatedResourceOperation.VerifyAbsent
                    ? "AbsenceUnconfirmed" : comparison.ToString();
        }
    }
}
