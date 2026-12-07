using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum IdentityReadMode { OwnerRead, PolicyOnly, OwnerMutation }
public enum IdentityReadOutcome { NotExecuted, Blocked, PolicyEvaluated, Verified, Failed, Cancelled }

public sealed record OwnedReadResource(string Id, RelatedResourceType Type, string Owner, int Value);
public sealed record IdentityReadStep(string Id, string Actor, string Resource, string OperationKey, IdentityReadMode Mode,
    ImmutableArray<string> DependsOn)
{
    public AssessmentOperation Operation { get; init; } = AssessmentOperation.Read;
    public int? IntendedValue { get; init; }
}
public sealed record MultiIdentityReadSequence(ImmutableArray<OwnedReadResource> Resources,
    ImmutableArray<ResourceRelationship> Relationships, ImmutableArray<IdentityReadStep> Steps);

public sealed record ReadSequenceActor(string Name, Guid Id, Guid OrganizationId);
public sealed record ReadSequenceResourceOwner(string Resource, ReadSequenceActor Owner);
public sealed record IdentityReadStepResult(int Order, IdentityReadStep Step, ReadSequenceActor? Actor,
    IdentityReadOutcome Outcome, bool? ExpectedAllowed = null, LifecycleReadBinding? Binding = null,
    ResponseObservation? Observation = null, ReadEvidence? Evidence = null, FindingVerdict? Verdict = null,
    string? Diagnostic = null)
{
    public RuntimeSequenceEvidence? RuntimeEvidence { get; init; }
}

public sealed record RuntimeMutationOrders(int Before, int Operation, int After);
public sealed record RuntimeMutationObservations(RelatedResourceEvent Before, RelatedResourceEvent Operation, RelatedResourceEvent After);
public sealed record RuntimeSequenceEvidence(LifecycleResourceBinding Resource, AccessRule Rule,
    string OperationProvenance, UnifiedAssessment Assessment, RuntimeMutationOrders? MutationOrders = null)
{
    public RuntimeMutationObservations? MutationObservations { get; init; }
}

public sealed record MultiIdentityReadResult(OpenApiLifecycleReadOutcome Outcome, OpenApiWorkflowResult? Workflow,
    ImmutableArray<ReadSequenceResourceOwner> Owners, ImmutableArray<LifecycleResourceBinding> Bindings, ImmutableArray<IdentityReadStepResult> Steps,
    LifecycleReadHistory? Lifecycle, ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics)
{
    internal MultiIdentityReadSequence? ExecutedDefinition { get; init; }
    internal ValidatedDetectionConfiguration? ExecutionModel { get; init; }
    public UnifiedDetectionReport? RuntimeAnalysis { get; init; }
    public string Scope => "Controlled local owner operations and logical authorization decisions. Policy-only steps make no HTTP request.";
}
