using BolaDetector.Application;

namespace BolaDetector.Engine;

internal static class RelatedResourceCleanup
{
    public static async Task RunAsync(RelatedResourcePlan plan, RelatedResourceRegistry registry)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;

        foreach (var id in plan.CleanupOrder)
        {
            var resource = registry[id];
            var session = resource.Session;
            if (resource.Cleanup == ResourceCleanupStatus.UnresolvedCreation)
            {
                var recovery = await RelatedResourceTransport.TryAsync(() => session.RecoverAsync(resource.Intent!, token), token,
                    new RelatedCreation(RelatedCreationOutcome.Unconfirmed), propagateCancellation: false);
                var recovered = registry.Bind(resource, recovery, recovered: true);
                registry.Record(resource, "Recovery", recovered ? "Confirmed" : "RecoveryUnconfirmed");
            }

            if (resource.Cleanup != ResourceCleanupStatus.Required)
                continue;
            if (plan.Dependents(id).Any(child => registry[child].Cleanup is not
                (ResourceCleanupStatus.Completed or ResourceCleanupStatus.NotRequired)))
            {
                resource.Cleanup = ResourceCleanupStatus.Failed;
                registry.Record(resource, "Cleanup", "BlockedByDependent");
                continue;
            }

            if (!resource.DeletionAcknowledged)
            {
                resource.DeletionAcknowledged = await RelatedResourceTransport.TryAsync(
                    () => session.DeleteAsync(resource.Identity!, token), token, false, propagateCancellation: false);
                registry.Record(resource, "CleanupDelete", resource.DeletionAcknowledged ? "Acknowledged" : "DeleteUnconfirmed");
            }

            var comparison = await RelatedResourceTransport.ObserveAsync(registry, resource, session, token, propagateCancellation: false);
            if (comparison != ResourceComparison.Absent)
                resource.Cleanup = ResourceCleanupStatus.Failed;
            registry.Record(resource, "CleanupVerifyAbsent", token.IsCancellationRequested ? "CleanupTimeout" : comparison.ToString());
        }
    }
}

internal static class RelatedResourceTransport
{
    public static async Task<T> TryAsync<T>(Func<Task<T>> operation, CancellationToken token, T unavailable,
        bool propagateCancellation = true)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            return await operation();
        }
        catch (OperationCanceledException) when (!propagateCancellation || !token.IsCancellationRequested)
        {
            return unavailable;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException)
        {
            return unavailable;
        }
    }

    public static async Task<ResourceComparison> ObserveAsync(RelatedResourceRegistry registry,
        RelatedResourceRegistry.Entry resource, IRelatedResourceSession session, CancellationToken token,
        bool propagateCancellation = true)
    {
        var observation = await TryAsync(() => session.ObserveAsync(resource.Identity!, token), token,
            new ResourceObservation(ResourceAvailability.Unavailable), propagateCancellation);
        return registry.Observe(resource, observation);
    }
}
