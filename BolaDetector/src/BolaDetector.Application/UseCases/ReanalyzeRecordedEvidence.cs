using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class ReanalyzeRecordedEvidence(ValidateRecordedEvidenceArtifact validator)
{
    public RecordedEvidenceReanalysis Execute(RecordedEvidenceArtifact artifact, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return AnalyzeValidated(validator.Execute(artifact), cancellationToken);
    }

    public RecordedEvidenceReanalysis Execute(RecordedEvidenceArtifactResult loaded, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        cancellationToken.ThrowIfCancellationRequested();
        return loaded.Succeeded ? Execute(loaded.Artifact!, cancellationToken) : AnalyzeValidated(loaded, cancellationToken);
    }

    internal static RecordedEvidenceReanalysis AnalyzeValidated(RecordedEvidenceArtifactResult validation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!validation.Succeeded)
            return new(ReanalysisOutcome.InvalidInput, null, null, [], validation.Diagnostics.IsDefaultOrEmpty
                ? [new("RE_INPUT", "$", "A validated recorded evidence artifact is required.")] : validation.Diagnostics);

        var artifact = validation.Artifact!;
        var context = new ReanalysisArtifactContext(artifact.Version, artifact.Id, artifact.AssessmentId, artifact.Operation,
            artifact.Source, artifact.OriginalVerdict, artifact.ExpectedAllowed, artifact.ExecutionId, artifact.ScenarioId,
            artifact.Sequence, artifact.UnresolvedCleanup, artifact.Limitations)
        {
            LogicalResource = artifact.LogicalResource,
            ResourceType = artifact.ResourceType,
            Rule = artifact.Rule
        };

        switch (artifact.Evidence)
        {
            case ArtifactReadEvidence read:
                if (artifact.ExpectedAllowed is not { } readAllowed)
                    return Missing("expectedAllowed", "Read classification requires the recorded expected decision.");
                if (read.BaselineVerified is not { } baseline || read.ProtectedDataMatched is not { } matched)
                    return Missing("evidence", "Read classification requires recorded baseline and protected-data comparison flags.");
                return Calculated(FindingAnalyzer.AnalyzeRead(readAllowed, read.StatusCode, baseline, matched,
                    read.ProtectedDataFingerprint, read.ResponseError));

            case ArtifactWriteEvidence write:
                if (artifact.ExpectedAllowed is not { } writeAllowed)
                    return Missing("expectedAllowed", "Write classification requires the recorded expected decision.");
                return Calculated(FindingAnalyzer.AnalyzeRecordedWrite(writeAllowed, write.StatusCode,
                    RecordedObservationValidation.ForClassification(write.Comparison, write.Issue!.Value)));

            case ArtifactDeleteEvidence delete:
                return Calculated(FindingAnalyzer.AnalyzeRecordedDelete(artifact.ExpectedAllowed, delete.StatusCode,
                    RecordedObservationValidation.ForClassification(delete.Comparison, delete.Issue!.Value)));

            default:
                return new(ReanalysisOutcome.Unavailable, context, null, [ReanalysisLimitation.PreparedEvidenceOnly],
                    [new("RE_RECONSTRUCTION", "evidence", "This evidence representation cannot be reconstructed.")]);
        }

        RecordedEvidenceReanalysis Missing(string field, string message) =>
            new(ReanalysisOutcome.Unavailable, context, null,
                [ReanalysisLimitation.PreparedEvidenceOnly, ReanalysisLimitation.ClassifierInputsMissing],
                [new("RE_INPUT_MISSING", field, message)]);

        RecordedEvidenceReanalysis Calculated(FindingAnalysis analysis)
        {
            ImmutableArray<ReanalysisLimitation> limitations = [ReanalysisLimitation.PreparedEvidenceOnly];
            if (artifact.Evidence.Issue is not null and not WriteEvidenceIssue.None)
                limitations = limitations.Add(ReanalysisLimitation.RestrictedObservationWindow);
            return new(ReanalysisOutcome.Calculated, context, analysis.Verdict, limitations, []);
        }
    }
}
