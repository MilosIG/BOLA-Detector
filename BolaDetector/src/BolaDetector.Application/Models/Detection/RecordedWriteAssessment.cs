using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed record WriteObservationScope(Guid ExecutionId, string LogicalResource, TestResource Resource, string? ParentId);
public sealed record ScopedWriteObservation(WriteObservationScope Scope, int Order, ResourceSnapshot Snapshot);

public sealed record RecordedWriteOperation(WriteObservationScope Scope, TestIdentity Actor, AccessRule Rule,
    int Order, int? StatusCode, bool Isolated);

public enum WriteEvidenceSource { Synthetic, Recorded, AuthorizedLifecycle }
public enum WriteEvidenceIssue { None, MissingObservation, ContextMismatch, ObservationOrder, UnusableState, AttributionUncertain }

public sealed record RecordedWriteAssessment(WriteEvidenceSource Source, WriteObservationScope Scope, Guid ActorId,
    string ProtectedField, int OperationOrder, bool? ExpectedAllowed, int? StatusCode, string? LifecycleOutcome,
    bool BeforeAvailable, bool AfterAvailable,
    WriteEvidenceIssue Issue, RecordedWriteEvidence StateEvidence, FindingAnalysis Finding)
{
    public int? BeforeOrder { get; internal init; }
    public int? AfterOrder { get; internal init; }
    internal bool? Isolated { get; init; }
}
