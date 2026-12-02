using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class CompareReplayResults
{
    private static readonly ImmutableArray<FindingVerdict> Verdicts = [.. Enum.GetValues<FindingVerdict>()];

    public ReplayComparisonEntry Compare(RecordedEvidenceReanalysis? result)
    {
        var diagnostics = result is null || result.Diagnostics.IsDefault ? [] : result.Diagnostics;
        var limitations = result is null || result.Limitations.IsDefault ? [] : result.Limitations;
        if (result is null)
            return Inconsistent(null, diagnostics, limitations);
        if (result.Outcome == ReanalysisOutcome.InvalidInput && result.Artifact is null && result.CalculatedVerdict is null)
            return new(result.Outcome, ReplayComparisonOutcome.InvalidInput, null, null, limitations, diagnostics);
        if (result.Artifact is not { } artifact || !HasContext(artifact))
            return Inconsistent(result.Outcome, diagnostics, limitations);

        return result.Outcome switch
        {
            ReanalysisOutcome.Calculated when result.CalculatedVerdict is { } calculated && Enum.IsDefined(calculated) =>
                new(result.Outcome, artifact.OriginalVerdict == calculated ? ReplayComparisonOutcome.Match : ReplayComparisonOutcome.Mismatch,
                    artifact, calculated, limitations, diagnostics),
            ReanalysisOutcome.Unavailable when result.CalculatedVerdict is null =>
                new(result.Outcome, ReplayComparisonOutcome.Unavailable, artifact, null, limitations, diagnostics),
            _ => Inconsistent(result.Outcome, diagnostics, limitations)
        };
    }

    public ReplayComparisonReport CompareBatch(IEnumerable<RecordedEvidenceReanalysis?> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var entries = results.Select(Compare).ToImmutableArray();
        var comparable = entries.Where(entry => entry.EvidenceSufficient)
            .ToLookup(entry => (entry.OriginalVerdict!.Value, entry.CalculatedVerdict!.Value));
        var matrix = new VerdictTransitionMatrix(Verdicts, [.. Verdicts.Select(original =>
            new VerdictTransitionRow(original, [.. Verdicts.Select(calculated => comparable[(original, calculated)].Count())]))]);
        var classified = entries.Where(entry => entry.Artifact is not null);
        return new(entries, Summarize(entries), matrix,
            [.. classified.GroupBy(entry => entry.Artifact!.Operation).OrderBy(group => group.Key)
                .Select(group => new OperationComparisonGroup(group.Key, Summarize(group)))],
            [.. classified.GroupBy(entry => entry.Artifact!.Source).OrderBy(group => group.Key)
                .Select(group => new SourceComparisonGroup(group.Key, Summarize(group)))],
            Summarize(entries.Where(entry => entry.Artifact is null)));
    }

    private static bool HasContext(ReanalysisArtifactContext artifact) =>
        artifact.Version > 0 && !string.IsNullOrWhiteSpace(artifact.Id) && !string.IsNullOrWhiteSpace(artifact.AssessmentId) &&
        Enum.IsDefined(artifact.Operation) && Enum.IsDefined(artifact.Source) && Enum.IsDefined(artifact.OriginalVerdict) &&
        !artifact.Limitations.IsDefault;

    private static ReplayComparisonEntry Inconsistent(ReanalysisOutcome? outcome, ImmutableArray<ArtifactDiagnostic> diagnostics,
        ImmutableArray<ReanalysisLimitation> limitations) =>
        new(outcome, ReplayComparisonOutcome.InvalidInput, null, null, limitations,
            [.. diagnostics, new("RC_INCONSISTENT", "$", "The reanalysis outcome, artifact context and calculated verdict are inconsistent.")]);

    private static ReplayComparisonSummary Summarize(IEnumerable<ReplayComparisonEntry> entries)
    {
        var counts = entries.ToLookup(entry => entry.Outcome);
        var matches = counts[ReplayComparisonOutcome.Match].Count();
        var mismatches = counts[ReplayComparisonOutcome.Mismatch].Count();
        var unavailable = counts[ReplayComparisonOutcome.Unavailable].Count();
        var invalid = counts[ReplayComparisonOutcome.InvalidInput].Count();
        return new(matches + mismatches + unavailable + invalid, matches, mismatches, unavailable, invalid);
    }
}
