using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum OpenApiLifecycleReadOutcome { Invalid, Incomplete, Cancelled, Verified }
public enum LifecycleReadStage { Prerequisites, Lifecycle, Binding, Authorization, Read, Evidence, Cleanup }
public enum LifecycleReadStageStatus { NotExecuted, Completed, Failed }
public sealed record LifecycleReadStageResult(LifecycleReadStage Stage, LifecycleReadStageStatus Status);
public sealed record LifecycleReadOperation(ApiOperation Operation, string DeclaredPath, LogicalReadVerificationCase Case,
    OpenApiIdentifierBinding Identifier);

public sealed record LifecycleResourceBinding(Guid ExecutionId, string LogicalResourceId, ResourceIdentity Identity,
    string Owner, string Organization, ResourceIdentity? Parent, Guid CreationKey, int ObservationOrder);

public sealed record LifecycleReadBinding(LifecycleResourceBinding Provenance, TestResource Resource, LifecycleReadOperation Selection);

public sealed record LifecycleReadResource(RelatedResource Definition, ResourceIdentity? Identity, bool Recovered,
    ResourceCleanupStatus Cleanup);

public sealed record LifecycleReadHistory(Guid ExecutionId, ImmutableArray<ResourceRelationship> Relationships,
    ImmutableArray<LifecycleReadResource> Resources, ImmutableArray<RelatedResourceEvent> Events, string? Failure,
    bool HasUnresolvedCleanup);

public sealed record OpenApiLifecycleReadResult(OpenApiLifecycleReadOutcome Outcome, OpenApiWorkflowResult? Workflow,
    LifecycleReadOperation? Selection, ImmutableArray<LifecycleResourceBinding> Resources, LifecycleReadBinding? ReadBinding,
    bool? ExpectedAllowed, ResponseObservation? Observation, ReadEvidence? Evidence, FindingVerdict? Verdict,
    LifecycleReadHistory? Lifecycle, ImmutableArray<LifecycleReadStageResult> Stages,
    ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics)
{
    public ImmutableArray<string> Limitations =>
        ["Authorized owner baseline for the local CRUD document Read.",
            "Attachment observations establish lifecycle relationships. The planned Read targets the document.",
            "Comparisons cover the configured title projection. No unauthorized disclosure was exercised."];
}
