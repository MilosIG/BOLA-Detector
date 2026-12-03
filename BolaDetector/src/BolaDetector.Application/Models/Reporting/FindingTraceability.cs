using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum TraceEvidenceStatus { Complete, Incomplete, PolicyOnly }
public sealed record TraceDiagnostic(string Code, string? StepId, string Message);

public sealed record RuntimeAssessmentTrace(string LogicalId, string? OccurrenceId, IdentityReadStep Step, int Order,
    ReadSequenceActor? Actor, bool? ExpectedAllowed, IdentityReadOutcome Outcome, TraceEvidenceStatus EvidenceStatus,
    LifecycleResourceBinding? Resource, ReadSequenceActor? Owner, string? ParentLogicalResource,
    LifecycleReadOperation? OpenApiOperation, RuntimeSequenceEvidence? Evidence, FindingVerdict? Verdict,
    ResourceCleanupStatus? Cleanup)
{
    public bool IsFinding => Verdict is FindingVerdict.ConfirmedViolation or FindingVerdict.PotentialViolation;
}

public sealed record RuntimeFindingTrace(string SequenceId, Guid? ExecutionId, OpenApiLifecycleReadOutcome Outcome,
    ImmutableArray<ResourceRelationship> Relationships, ImmutableArray<RuntimeAssessmentTrace> Steps,
    ImmutableArray<TraceDiagnostic> Diagnostics)
{
    public ImmutableArray<LifecycleResourceBinding> Bindings { get; init; } = [];
    public OpenApiWorkflowResult? Workflow { get; init; }
    public ImmutableArray<OpenApiInspectionDiagnostic> ExecutionDiagnostics { get; init; } = [];
    public bool Complete => ExecutionId.HasValue && !Diagnostics.IsDefault && Diagnostics.IsEmpty && !Steps.IsDefaultOrEmpty &&
        Steps.All(step => step.EvidenceStatus is TraceEvidenceStatus.Complete or TraceEvidenceStatus.PolicyOnly);
}

public sealed record HistoricalFindingTrace(Guid? FindingId, Guid? ExecutionId, Guid? ScenarioId, string? AssessmentId,
    FindingVerdict? Verdict, AssessmentSource? Source, RecordedEvidenceArtifact? Artifact,
    ImmutableArray<TraceDiagnostic> Diagnostics);
