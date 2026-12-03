using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed record AttachmentMutationIntent(string Resource, int? WriteValue, bool Delete);
public sealed record LifecycleGenerationConfiguration(ImmutableArray<OwnedReadResource> Resources,
    ImmutableArray<ResourceRelationship> Relationships, ImmutableArray<AttachmentMutationIntent> AttachmentMutations = default);

public enum ExecutableGenerationOutcome { Generated, Incomplete, Invalid, Cancelled }
public enum GeneratedOperationOrigin { OpenApiRead, ExplicitAttachmentIntent }

public sealed record GeneratedStepPlan(string StepId, GeneratedOperationOrigin Origin, ReadSequenceActor Actor,
    AccessRule Rule, LifecycleReadOperation? OpenApiOperation, ImmutableArray<RelatedResourceOperation> MutationObservationWindow)
{
    public AuthorizationContext Context => AuthorizationContext.Owner;
    public bool ExpectedAllowed => true;
}

public sealed class ExecutableSequenceGeneration
{
    internal ExecutableSequenceGeneration(ExecutableGenerationOutcome outcome, OpenApiWorkflowResult? workflow,
        MultiIdentityReadSequence? sequence, RelatedResourceSequence? lifecycle, ImmutableArray<GeneratedStepPlan> steps,
        ImmutableArray<LogicalReadVerificationCase> logicalOnlyCases, ImmutableArray<OpenApiInspectionDiagnostic> diagnostics,
        OpenApiDiscoveryResult? discovery = null, ValidatedDetectionConfiguration? model = null, SequenceDependencyGraph? dependencyGraph = null)
    {
        Outcome = outcome;
        Workflow = workflow;
        Sequence = sequence;
        Lifecycle = lifecycle;
        DependencyGraph = dependencyGraph;
        Steps = steps;
        LogicalOnlyCases = logicalOnlyCases;
        Diagnostics = diagnostics;
        Discovery = discovery;
        Model = model;
    }

    public ExecutableGenerationOutcome Outcome { get; }
    public OpenApiWorkflowResult? Workflow { get; }
    public MultiIdentityReadSequence? Sequence { get; }
    public RelatedResourceSequence? Lifecycle { get; }
    public SequenceDependencyGraph? DependencyGraph { get; }
    public bool SequenceValidated => Sequence is not null;
    public bool RequiresVerifiedCleanup => SequenceValidated;
    public ImmutableArray<GeneratedStepPlan> Steps { get; }
    public ImmutableArray<LogicalReadVerificationCase> LogicalOnlyCases { get; }
    public ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics { get; }
    public string Scope => "Executable local owner document Reads and explicitly requested owner attachment mutations.";
    public string Limitation => "Unselected authorization cases remain logical. Attachment mutations use the controlled lifecycle profile.";
    internal OpenApiDiscoveryResult? Discovery { get; }
    internal ValidatedDetectionConfiguration? Model { get; }
}
