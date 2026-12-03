using System.Collections.Immutable;

namespace BolaDetector.Application;

public enum RelatedResourceType { Document, Attachment }
public enum ResourceRelationshipKind { ParentChild, Dependency }
public enum RelatedResourceOperation { Create, Observe, Update, Delete, VerifyAbsent }
public enum ResourceAvailability { Unavailable, Present, Absent }
public enum ResourceComparison { Unavailable, Initial, Unchanged, Modified, Unexpected, IdentityMismatch, RelationshipMismatch, Absent }

public sealed record RelatedResource(string Id, RelatedResourceType Type);
/// <summary>The source depends on the target. ParentChild also requires independently observed parent identity.</summary>
public sealed record ResourceRelationship(string Source, string Target, ResourceRelationshipKind Kind);
public sealed record RelatedResourceStep(string Resource, RelatedResourceOperation Operation, int? Value = null);
public sealed record RelatedResourceSequence(ImmutableArray<RelatedResource> Resources,
    ImmutableArray<ResourceRelationship> Relationships, ImmutableArray<RelatedResourceStep> Steps);

public sealed record ResourceIdentity(Guid Id, RelatedResourceType Type);
public sealed record ResourceState(ResourceIdentity Identity, string Owner, string Organization, ResourceIdentity? Parent, int Value);
public sealed record ResourceObservation(ResourceAvailability Availability, ResourceState? State = null);
public sealed record RelatedResourceSnapshot(int Order, ResourceIdentity ExpectedIdentity, ResourceIdentity? ExpectedParent,
    int ExpectedValue, ResourceObservation Observation, ResourceComparison Comparison)
{
    public bool ParentVerified => ExpectedParent is not null && Observation.State?.Parent == ExpectedParent;
}
public sealed record ResourceCreationIntent(Guid Key, RelatedResourceType Type, ResourceIdentity? Parent, int Value);
public enum RelatedCreationOutcome { Rejected, Unconfirmed, Confirmed }
public sealed record RelatedCreation(RelatedCreationOutcome Outcome, ResourceCreationIntent? Intent = null, ResourceState? State = null);

public interface IRelatedResourceSession
{
    string Owner { get; }
    string Organization { get; }
    Task<RelatedCreation> CreateAsync(ResourceCreationIntent intent, CancellationToken cancellationToken);
    Task<RelatedCreation> RecoverAsync(ResourceCreationIntent intent, CancellationToken cancellationToken);
    Task<ResourceObservation> ObserveAsync(ResourceIdentity identity, CancellationToken cancellationToken);
    Task<bool> UpdateAsync(ResourceIdentity identity, int value, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(ResourceIdentity identity, CancellationToken cancellationToken);
}

public interface IRelatedResourceSessionFactory
{
    IRelatedResourceSession Open();
}

public interface IRelatedResourceSequenceExecutor
{
    Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence, CancellationToken cancellationToken);
}

public interface ILiveRelatedResourceSequenceExecutor : IRelatedResourceSequenceExecutor
{
    Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence,
        Func<RelatedResourceResult, CancellationToken, Task> observeBeforeCleanup, CancellationToken cancellationToken);
}

public interface IOwnerRelatedResourceSessionFactory
{
    IRelatedResourceSession Open(ConfiguredIdentity owner, ValidatedDetectionConfiguration configuration);
}

public interface IOwnerRelatedResourceSequenceExecutor
{
    Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence,
        ImmutableDictionary<string, ConfiguredIdentity> owners, ValidatedDetectionConfiguration configuration,
        Func<RelatedResourceResult, CancellationToken, Task> observeBeforeCleanup, CancellationToken cancellationToken);
}

public sealed record LiveAttachmentMutation(LifecycleResourceBinding Binding, RelatedResourceOperation Operation, int? Value);

// Transient evaluator input. Lifecycle snapshots contain protected values.
public sealed record LiveMutationWindow(RelatedResourceResult Lifecycle, int? OperationOrder, string? Diagnostic);

public interface IOwnerRuntimeResourceSequenceExecutor : IOwnerRelatedResourceSequenceExecutor
{
    Task<RelatedResourceResult> ExecuteRuntimeAsync(RelatedResourceSequence sequence,
        ImmutableDictionary<string, ConfiguredIdentity> owners, ValidatedDetectionConfiguration configuration,
        Func<RelatedResourceResult, Func<LiveAttachmentMutation, Task<LiveMutationWindow>>, CancellationToken, Task> observeBeforeCleanup,
        CancellationToken cancellationToken);
}

public sealed record RelatedResourceEvent(int Order, string Resource, string Operation, string Outcome);
public sealed record TrackedRelatedResource(RelatedResource Definition, Guid CreationKey, ResourceIdentity? Identity,
    bool Recovered, ResourceCleanupStatus Cleanup, RelatedResourceSnapshot? LastConfirmedState,
    ImmutableArray<RelatedResourceSnapshot> Observations);
public sealed record RelatedResourceResult(Guid ExecutionId, string Owner, string Organization,
    ImmutableArray<ResourceRelationship> Relationships, ImmutableArray<TrackedRelatedResource> Resources,
    ImmutableArray<RelatedResourceEvent> History, string? Failure, bool Cancelled)
{
    public bool HasUnresolvedCleanup => Resources.Any(resource => resource.Cleanup is ResourceCleanupStatus.Required
        or ResourceCleanupStatus.Failed or ResourceCleanupStatus.UnresolvedCreation);
    public bool Succeeded => Failure is null && !Cancelled && !HasUnresolvedCleanup;
}
