using System.Collections.Immutable;

namespace BolaDetector.Application;

public enum ReplayWorkflowMode { InMemory, PreparedEvidence, Persisted }
public enum ReplayWorkflowStage { Construction, Validation, Persistence, Loading, RoundTripValidation, Reanalysis, Comparison, Consistency }
public enum ReplayStageStatus { Completed, Failed, NotExecuted, NotApplicable }
public enum ReplayWorkflowOutcome { Completed, Incomplete, Inconsistent }

public abstract record ReplayWorkflowInput
{
    private ReplayWorkflowInput() { }

    public sealed record InMemory(RecordedEvidenceArtifact Artifact, string? RoundTripPath = null) : ReplayWorkflowInput;
    public sealed record PreparedEvidence(UnifiedAssessment Assessment, RelatedResourceResult? Lifecycle = null,
        string? RoundTripPath = null, int Version = ValidateRecordedEvidenceArtifact.CurrentVersion) : ReplayWorkflowInput;
    public sealed record Persisted(string Path) : ReplayWorkflowInput;
}

public sealed record ReplayWorkflowStageResult(ReplayWorkflowStage Stage, ReplayStageStatus Status,
    ImmutableArray<ArtifactDiagnostic> Diagnostics);

public sealed record ReplayWorkflowEntryResult(ReplayWorkflowMode Mode, ImmutableArray<ReplayWorkflowStageResult> Stages,
    ReplayComparisonEntry Comparison)
{
    public bool? HasRecordedSequence => Comparison.Artifact?.HasSequence;
}

public sealed record ReplayRepeatedIdentity(string Id, ImmutableArray<int> EntryIndexes);

public sealed record ReplayWorkflowResult(ReplayWorkflowOutcome Outcome, ImmutableArray<ReplayWorkflowEntryResult> Entries,
    ReplayComparisonReport Comparison, ImmutableArray<ReplayRepeatedIdentity> RepeatedIdentities,
    ImmutableArray<ArtifactDiagnostic> ConsistencyDiagnostics)
{
    public const string Interpretation = "Reanalysis uses prepared evidence. Agreement measures classification consistency. " +
        "Classification correctness requires independent evidence. Sequences are historical metadata. " +
        "This workflow collects zero fresh authorization observations. Live vulnerability reproduction is outside its scope.";
    public string Scope => Interpretation;
}
