using System.Collections.Immutable;
using BolaDetector.Application;

namespace BolaDetector.Engine;

public sealed class RelatedResourceSequenceExecutor(IRelatedResourceSessionFactory sessions,
    IOwnerRelatedResourceSessionFactory? ownerSessions) : ILiveRelatedResourceSequenceExecutor, IOwnerRuntimeResourceSequenceExecutor
{
    public RelatedResourceSequenceExecutor(IRelatedResourceSessionFactory sessions) : this(sessions, null) { }

    public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(sequence, null, cancellationToken);

    public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence,
        Func<RelatedResourceResult, CancellationToken, Task> observeBeforeCleanup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(observeBeforeCleanup);
        return ExecuteCoreAsync(sequence, observeBeforeCleanup, cancellationToken);
    }

    private Task<RelatedResourceResult> ExecuteCoreAsync(RelatedResourceSequence sequence,
        Func<RelatedResourceResult, CancellationToken, Task>? observeBeforeCleanup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        var plan = new RelatedResourcePlan(sequence);
        var session = sessions.Open();
        return ExecutePlanAsync(sequence, plan, new(sequence, _ => session, session.Owner, session.Organization),
            observeBeforeCleanup, cancellationToken);
    }

    public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence,
        ImmutableDictionary<string, ConfiguredIdentity> owners, ValidatedDetectionConfiguration configuration,
        Func<RelatedResourceResult, CancellationToken, Task> observeBeforeCleanup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(observeBeforeCleanup);
        var (plan, registry) = OpenOwnerPlan(sequence, owners, configuration, cancellationToken);
        return ExecutePlanAsync(sequence, plan, registry, observeBeforeCleanup, cancellationToken);
    }

    public Task<RelatedResourceResult> ExecuteRuntimeAsync(RelatedResourceSequence sequence,
        ImmutableDictionary<string, ConfiguredIdentity> owners, ValidatedDetectionConfiguration configuration,
        Func<RelatedResourceResult, Func<LiveAttachmentMutation, Task<LiveMutationWindow>>, CancellationToken, Task> observeBeforeCleanup,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(observeBeforeCleanup);
        var (plan, registry) = OpenOwnerPlan(sequence, owners, configuration, cancellationToken);
        return ExecutePlanAsync(sequence, plan, registry, async (live, token) =>
        {
            var active = true;
            try
            {
                await observeBeforeCleanup(live, mutation => active
                    ? ExecuteMutationAsync(mutation, plan, registry, token)
                    : throw new InvalidOperationException("The live lifecycle window has closed."), token);
            }
            finally
            {
                active = false;
            }
        }, cancellationToken);
    }

    private (RelatedResourcePlan Plan, RelatedResourceRegistry Registry) OpenOwnerPlan(RelatedResourceSequence sequence,
        ImmutableDictionary<string, ConfiguredIdentity> owners, ValidatedDetectionConfiguration configuration, CancellationToken cancellationToken)
    {
        var plan = new RelatedResourcePlan(sequence);
        if (ownerSessions is null || owners.Count != sequence.Resources.Length ||
            sequence.Steps.Any(step => step.Operation is not (RelatedResourceOperation.Create or RelatedResourceOperation.Observe)) ||
            sequence.Resources.Any(resource => !owners.TryGetValue(resource.Id, out var owner) ||
                !configuration.Identities.Contains(owner)) ||
            sequence.Relationships.Any(edge => edge.Kind == ResourceRelationshipKind.ParentChild && owners[edge.Source] != owners[edge.Target]))
            throw new ArgumentException("Owner-scoped lifecycle requires Create and Observe steps, configured owners and same-owner attachments.", nameof(sequence));

        cancellationToken.ThrowIfCancellationRequested();
        var scoped = owners.Values.Distinct().ToDictionary(owner => owner, owner => ownerSessions.Open(owner, configuration));
        if (scoped.Any(pair => pair.Key.Name != pair.Value.Owner))
            throw new InvalidOperationException("A lifecycle session did not match its assigned owner.");
        return (plan, new RelatedResourceRegistry(sequence, id => scoped[owners[id]], "", ""));
    }

    private static async Task<LiveMutationWindow> ExecuteMutationAsync(LiveAttachmentMutation mutation, RelatedResourcePlan plan,
        RelatedResourceRegistry registry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (mutation.Binding.Identity.Type != RelatedResourceType.Attachment ||
            mutation.Operation is not (RelatedResourceOperation.Update or RelatedResourceOperation.Delete) ||
            (mutation.Operation == RelatedResourceOperation.Update) != mutation.Value.HasValue ||
            !registry.Matches(mutation.Binding))
            return new(registry.Snapshot(null, false), null, "InvalidLiveMutationBinding");

        var resource = registry[mutation.Binding.LogicalResourceId];
        var session = resource.Session;
        var deletion = mutation.Operation == RelatedResourceOperation.Delete;
        if (deletion && plan.Dependents(resource.Definition.Id).Any(id => registry[id].Cleanup != ResourceCleanupStatus.Completed))
            return new(registry.Snapshot(null, false), null, "LiveDependentResource");

        var pre = await RelatedResourceTransport.ObserveAsync(registry, resource, session, token);
        registry.Record(resource, nameof(RelatedResourceOperation.Observe), pre.ToString());
        if (pre is not (ResourceComparison.Initial or ResourceComparison.Unchanged or ResourceComparison.Modified))
            return new(registry.Snapshot(null, false), null, "MutationBaselineUnverified");

        var mutationError = await ExecuteStepAsync(new(resource.Definition.Id, mutation.Operation, mutation.Value), resource,
            plan, registry, session, token);
        var order = registry.Record(resource, mutation.Operation.ToString(), mutationError ?? "Acknowledged");
        var post = await RelatedResourceTransport.ObserveAsync(registry, resource, session, token);
        registry.Record(resource, deletion ? nameof(RelatedResourceOperation.VerifyAbsent) : nameof(RelatedResourceOperation.Observe), post.ToString());
        if (deletion && post is ResourceComparison.Initial or ResourceComparison.Unchanged or ResourceComparison.Modified or ResourceComparison.Unexpected)
            resource.DeletionAcknowledged = false;
        var window = registry.Snapshot(null, false) with { Owner = session.Owner, Organization = session.Organization };
        return new(window, order, mutationError);
    }

    private static async Task<RelatedResourceResult> ExecutePlanAsync(RelatedResourceSequence sequence, RelatedResourcePlan plan,
        RelatedResourceRegistry registry, Func<RelatedResourceResult, CancellationToken, Task>? observeBeforeCleanup,
        CancellationToken cancellationToken)
    {
        string? failure = null;
        try
        {
            foreach (var step in sequence.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resource = registry[step.Resource];
                var error = await ExecuteStepAsync(step, resource, plan, registry, resource.Session, cancellationToken);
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
            await RelatedResourceCleanup.RunAsync(plan, registry);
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
