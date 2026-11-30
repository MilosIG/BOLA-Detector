using System.Collections.Immutable;
using BolaDetector.Application;

namespace BolaDetector.Engine;

internal sealed class RelatedResourceRegistry(RelatedResourceSequence sequence, IRelatedResourceSession session)
{
    private readonly Guid executionId = Guid.NewGuid();
    private readonly Dictionary<string, Entry> entries = sequence.Resources.ToDictionary(item => item.Id, item => new Entry(item));
    private readonly List<RelatedResourceEvent> history = [];

    public Entry this[string id] => entries[id];

    public void Record(Entry resource, string operation, string outcome) =>
        history.Add(new(history.Count + 1, resource.Definition.Id, operation, outcome));

    public bool Bind(Entry resource, RelatedCreation evidence, bool recovered)
    {
        var state = evidence.State;
        if (evidence.Outcome != RelatedCreationOutcome.Confirmed || evidence.Intent != resource.Intent ||
            state is null || state.Identity.Id == Guid.Empty || state.Identity.Type != resource.Definition.Type ||
            state.Owner != session.Owner || state.Organization != session.Organization ||
            state.Parent != resource.Intent!.Parent || state.Value != resource.Intent.Value ||
            entries.Values.Any(item => item.Identity?.Id == state.Identity.Id))
            return false;

        resource.Identity = state.Identity;
        resource.Recovered = recovered;
        resource.Cleanup = ResourceCleanupStatus.Required;
        return true;
    }

    public ResourceComparison Observe(Entry resource, ResourceObservation observation)
    {
        var comparison = Compare(resource, observation);
        // Keep typed observations only for evidence that matches this session's identity and ownership.
        if (comparison is ResourceComparison.IdentityMismatch or ResourceComparison.Unavailable)
            observation = new(ResourceAvailability.Unavailable);

        var snapshot = new RelatedResourceSnapshot(history.Count + 1, resource.Identity!, resource.Intent!.Parent,
            resource.ExpectedValue, observation, comparison);
        resource.Observations.Add(snapshot);
        if (comparison is ResourceComparison.Initial or ResourceComparison.Unchanged or ResourceComparison.Modified
            or ResourceComparison.Unexpected or ResourceComparison.Absent)
            resource.LastConfirmed = snapshot;
        if (comparison == ResourceComparison.Absent)
            resource.Cleanup = ResourceCleanupStatus.Completed;
        return comparison;
    }

    private ResourceComparison Compare(Entry resource, ResourceObservation observation)
    {
        if (observation is { Availability: ResourceAvailability.Absent, State: null })
            return ResourceComparison.Absent;
        if (observation is not { Availability: ResourceAvailability.Present, State: { } state })
            return ResourceComparison.Unavailable;
        if (state.Identity != resource.Identity || state.Owner != session.Owner || state.Organization != session.Organization)
            return ResourceComparison.IdentityMismatch;
        if (state.Parent != resource.Intent!.Parent)
            return ResourceComparison.RelationshipMismatch;
        if (state.Value != resource.ExpectedValue)
            return ResourceComparison.Unexpected;
        if (resource.LastConfirmed?.Observation.State is not { } previous)
            return ResourceComparison.Initial;
        return previous.Value != state.Value ? ResourceComparison.Modified : ResourceComparison.Unchanged;
    }

    public RelatedResourceResult Snapshot(string? failure, bool cancelled) => new(executionId, session.Owner, session.Organization,
        sequence.Relationships, sequence.Resources.Select(definition => entries[definition.Id].Snapshot()).ToImmutableArray(),
        history.ToImmutableArray(), failure, cancelled);

    internal sealed class Entry(RelatedResource definition)
    {
        public RelatedResource Definition { get; } = definition;
        public Guid Key { get; } = Guid.NewGuid();
        public ResourceCreationIntent? Intent { get; set; }
        public ResourceIdentity? Identity { get; set; }
        public bool Recovered { get; set; }
        public bool DeletionAcknowledged { get; set; }
        public int ExpectedValue { get; set; }
        public ResourceCleanupStatus Cleanup { get; set; }
        public RelatedResourceSnapshot? LastConfirmed { get; set; }
        public List<RelatedResourceSnapshot> Observations { get; } = [];
        public TrackedRelatedResource Snapshot() => new(Definition, Key, Identity, Recovered, Cleanup, LastConfirmed,
            Observations.ToImmutableArray());
    }
}
