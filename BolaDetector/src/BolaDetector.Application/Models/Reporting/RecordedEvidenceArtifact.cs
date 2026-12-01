using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum ArtifactLimitation
{
    MissingExecutionScope, MissingResourceType, MissingRule, MissingExpectedDecision, ReadComparisonNotRecorded,
    PreparedComparisonsOnly, ObservationWindowIncomplete, SequenceNotRecorded
}

public abstract record ArtifactEvidence(int? StatusCode, WriteEvidenceIssue? Issue);
public sealed record ArtifactReadEvidence(int? StatusCode, int BodyBytes, bool ResponseError, string? ProtectedDataFingerprint,
    bool? BaselineVerified, bool? ProtectedDataMatched)
    : ArtifactEvidence(StatusCode, null);
public sealed record ArtifactWriteEvidence(int? StatusCode, WriteEvidenceIssue? Issue, int OperationOrder,
    bool BeforeAvailable, bool AfterAvailable, RecordedWriteEvidence Comparison,
    int? BeforeOrder, int? AfterOrder, bool? Isolated, ArtifactStepOutcome? LifecycleOutcome)
    : ArtifactEvidence(StatusCode, Issue);
public sealed record ArtifactDeleteEvidence(int? StatusCode, WriteEvidenceIssue? Issue, int OperationOrder,
    bool BeforeAvailable, bool AfterAvailable, bool BaselineVerified, DeleteResultingState ResultingState, RecordedDeleteEvidence Comparison,
    int? BeforeOrder, int? AfterOrder, bool? Isolated, ArtifactStepOutcome? LifecycleOutcome)
    : ArtifactEvidence(StatusCode, Issue);

public enum ArtifactStepCategory { Create, Observe, Update, Delete, VerifyAbsent, Recovery, Cleanup, CleanupDelete, CleanupVerifyAbsent }
public enum ArtifactStepOutcome
{
    Unrecognized, Succeeded, Acknowledged, Confirmed, RecoveryUnconfirmed, BlockedByDependent, CleanupTimeout,
    ResourceUnavailable, CreateRejected, CreateUnconfirmed, UpdateUnconfirmed, DeleteUnconfirmed, AbsenceUnconfirmed,
    Unavailable, Initial, Unchanged, Modified, Unexpected, IdentityMismatch, RelationshipMismatch, Absent
}

public sealed record ArtifactSequenceStep(string Id, int Order, ArtifactStepCategory Category, string LogicalResource,
    ImmutableArray<string> Dependencies, ArtifactStepOutcome Outcome, ResourceAvailability? Availability,
    ResourceComparison? Comparison, bool? ParentVerified);

public sealed record ArtifactSequence(Guid ExecutionId, AssessmentSource Source, ImmutableArray<RelatedResource> Resources,
    ImmutableArray<ResourceRelationship> Relationships, ImmutableArray<ArtifactSequenceStep> Steps);

public sealed record RecordedEvidenceArtifact(int Version, string Id, string AssessmentId, AssessmentOperation Operation,
    AssessmentSource Source, FindingVerdict OriginalVerdict, Guid? ExecutionId, Guid? ScenarioId, string? LogicalResource,
    string? ResourceType, AccessRule? Rule, bool? ExpectedAllowed, ArtifactEvidence Evidence, ArtifactSequence? Sequence,
    bool? UnresolvedCleanup, ImmutableArray<ArtifactLimitation> Limitations)
{
    public bool HasSequence => Sequence is not null;
}

public sealed record ArtifactDiagnostic(string Code, string Location, string Message);

public sealed record RecordedEvidenceArtifactResult(RecordedEvidenceArtifact? Artifact, ImmutableArray<ArtifactDiagnostic> Diagnostics)
{
    public bool Succeeded => Artifact is not null && Diagnostics.IsEmpty;
}
