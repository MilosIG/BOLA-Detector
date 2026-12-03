using System.Collections.Immutable;

namespace BolaDetector.Application;

public enum EvidencePreservationStatus { Preserved, NotPreserved, IncompleteEvidence, InvalidCandidate, Inconclusive }
public enum EvidencePreservationCriterion { Finding, Authorization, Resource, Operation, Step, SemanticEvidence, Dependency, Cleanup }

public sealed record EvidencePreservationDiagnostic(EvidencePreservationCriterion Criterion, string Message,
    string? StepId = null, string? LogicalResourceId = null, string? EvidenceReference = null,
    SequenceDependency? Dependency = null);

public sealed record EvidencePreservationAssessment(EvidencePreservationStatus Status,
    ImmutableArray<EvidencePreservationDiagnostic> Diagnostics);

public sealed class EvidencePreservationSpecification
{
    internal EvidencePreservationSpecification(Guid findingId, Guid executionId, ExecutableSequenceGeneration original,
        AuthorizationVerification evidence, ImmutableArray<string> requiredSteps, ImmutableArray<SequenceDependency> dependencies)
    {
        FindingId = findingId;
        OriginalExecutionId = executionId;
        Original = original;
        Evidence = evidence;
        RequiredStepIds = requiredSteps;
        RequiredDependencies = dependencies;
    }

    public Guid FindingId { get; }
    public Guid OriginalExecutionId { get; }
    public AuthorizationVerification Evidence { get; }
    public ImmutableArray<string> RequiredStepIds { get; }
    public ImmutableArray<SequenceDependency> RequiredDependencies { get; }
    public IEnumerable<SequenceDependency> RequiredCleanup =>
        RequiredDependencies.Where(edge => edge.Kind == SequenceDependencyKind.Cleanup);
    internal ExecutableSequenceGeneration Original { get; }
}
