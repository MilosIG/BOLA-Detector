using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum ReanalysisOutcome { InvalidInput, Unavailable, Calculated }
public enum ReanalysisLimitation { PreparedEvidenceOnly, ClassifierInputsMissing, RestrictedObservationWindow }

public sealed record ReanalysisArtifactContext(int Version, string Id, string AssessmentId, AssessmentOperation Operation,
    AssessmentSource Source, FindingVerdict OriginalVerdict, bool? ExpectedAllowed, Guid? ExecutionId, Guid? ScenarioId,
    ArtifactSequence? Sequence, bool? UnresolvedCleanup, ImmutableArray<ArtifactLimitation> Limitations)
{
    public bool HasSequence => Sequence is not null;
    public string? LogicalResource { get; init; }
    public string? ResourceType { get; init; }
    public AccessRule? Rule { get; init; }
}

public sealed record RecordedEvidenceReanalysis(ReanalysisOutcome Outcome, ReanalysisArtifactContext? Artifact,
    FindingVerdict? CalculatedVerdict, ImmutableArray<ReanalysisLimitation> Limitations, ImmutableArray<ArtifactDiagnostic> Diagnostics)
{
    public bool EvidenceSufficient => Outcome == ReanalysisOutcome.Calculated;
}
