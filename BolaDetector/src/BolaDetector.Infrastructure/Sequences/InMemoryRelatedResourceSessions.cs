using BolaDetector.Application;

namespace BolaDetector.Infrastructure;

// The session owns its data, synthetic identity, and correlation records.
public sealed class InMemoryRelatedResourceSessions : IRelatedResourceSessionFactory
{
    public IRelatedResourceSession Open() => new Session();

    private sealed class Session : IRelatedResourceSession
    {
        private readonly object gate = new();
        private readonly Dictionary<Guid, ResourceState> active = [];
        private readonly Dictionary<Guid, RelatedCreation> creations = [];

        public string Owner => "alice";
        public string Organization => "org-a";

        public Task<RelatedCreation> CreateAsync(ResourceCreationIntent intent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (creations.TryGetValue(intent.Key, out var previous))
                    return Task.FromResult(previous.Intent == intent && active.ContainsKey(previous.State!.Identity.Id)
                        ? previous : new(RelatedCreationOutcome.Rejected));

                var validParent = intent.Type switch
                {
                    RelatedResourceType.Document => intent.Parent is null,
                    RelatedResourceType.Attachment => intent.Parent is { Type: RelatedResourceType.Document } parent &&
                        Find(parent) is not null,
                    _ => false
                };
                if (!validParent || intent.Key == Guid.Empty)
                    return Task.FromResult(new RelatedCreation(RelatedCreationOutcome.Rejected));

                var identity = new ResourceIdentity(Guid.NewGuid(), intent.Type);
                var state = new ResourceState(identity, Owner, Organization, intent.Parent, intent.Value);
                var result = new RelatedCreation(RelatedCreationOutcome.Confirmed, intent, state);
                active.Add(identity.Id, state);
                creations.Add(intent.Key, result);
                return Task.FromResult(result);
            }
        }

        public Task<RelatedCreation> RecoverAsync(ResourceCreationIntent intent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
                return Task.FromResult(creations.TryGetValue(intent.Key, out var previous) && previous.Intent == intent
                    ? previous : new(RelatedCreationOutcome.Unconfirmed));
        }

        public Task<ResourceObservation> ObserveAsync(ResourceIdentity identity, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (!active.ContainsKey(identity.Id))
                    return Task.FromResult(new ResourceObservation(ResourceAvailability.Absent));
                return Task.FromResult(Find(identity) is { } state
                    ? new ResourceObservation(ResourceAvailability.Present, state)
                    : new ResourceObservation(ResourceAvailability.Unavailable));
            }
        }

        public Task<bool> UpdateAsync(ResourceIdentity identity, int value, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (Find(identity) is not { } state)
                    return Task.FromResult(false);
                active[identity.Id] = state with { Value = value };
                return Task.FromResult(true);
            }
        }

        public Task<bool> DeleteAsync(ResourceIdentity identity, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
                return Task.FromResult(Find(identity) is not null &&
                    active.Values.All(state => state.Parent != identity) && active.Remove(identity.Id));
        }

        private ResourceState? Find(ResourceIdentity identity) =>
            active.TryGetValue(identity.Id, out var state) && state.Identity == identity &&
                state.Owner == Owner && state.Organization == Organization ? state : null;
    }
}
