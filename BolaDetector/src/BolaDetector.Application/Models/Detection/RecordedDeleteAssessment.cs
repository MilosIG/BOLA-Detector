using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum DeleteObservationAuthority { Unconfirmed, IndependentAuthorizedObserver }
public enum DeleteEvidenceSource { Recorded, Synthetic, AuthorizedInMemoryLifecycle, AuthorizedHttpLifecycle }
public enum DeleteResultingState { Unconfirmed, Unavailable, Inconsistent, Present, VerifiedAbsent }

/// <summary>For present state, Scope identifies the independently verified resource. For absence it identifies the observation request.</summary>
public sealed record ScopedDeleteObservation(WriteObservationScope Scope, int Order, ResourceAvailability Availability,
    DeleteObservationAuthority Authority);

public sealed record RecordedDeleteOperation(WriteObservationScope Scope, TestIdentity Actor, AccessRule? Rule,
    int Order, int? StatusCode, bool Isolated);

public sealed record RecordedDeleteAssessment(DeleteEvidenceSource Source, WriteObservationScope Scope, Guid ActorId,
    int OperationOrder, bool? ExpectedAllowed, int? StatusCode, string? LifecycleOutcome,
    bool BeforeAvailable, bool AfterAvailable, bool BaselineVerified, DeleteResultingState ResultingState,
    WriteEvidenceIssue Issue, RecordedDeleteEvidence StateEvidence, FindingAnalysis Finding)
{
    public int? BeforeOrder { get; internal init; }
    public int? AfterOrder { get; internal init; }
    internal bool? Isolated { get; init; }
}
