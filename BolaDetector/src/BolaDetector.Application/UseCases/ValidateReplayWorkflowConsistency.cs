using System.Collections.Immutable;

namespace BolaDetector.Application;

public sealed class ValidateReplayWorkflowConsistency
{
    public ImmutableArray<ArtifactDiagnostic> ValidateEntry(RecordedEvidenceArtifact? initial, RecordedEvidenceArtifact? final,
        RecordedEvidenceReanalysis reanalysis, ReplayComparisonEntry comparison)
    {
        var diagnostics = ImmutableArray.CreateBuilder<ArtifactDiagnostic>();
        // Validated versioned identity binds artifact content, including sequence history.
        if (initial is not null && final is not null &&
            (initial.Id != final.Id || initial.Version != final.Version))
            diagnostics.Add(new("RW_IDENTITY", "loading", "The loaded artifact differs from the validated source artifact."));

        if (final is null)
        {
            if (reanalysis is not { Outcome: ReanalysisOutcome.InvalidInput, Artifact: null, CalculatedVerdict: null })
                diagnostics.Add(new("RW_CONTEXT", "reanalysis", "A rejected entry must have no artifact context or calculated verdict."));
        }
        else if (reanalysis.Artifact is not { } context ||
            context.Id != final.Id || context.Version != final.Version || context.AssessmentId != final.AssessmentId ||
            context.OriginalVerdict != final.OriginalVerdict || context.Operation != final.Operation || context.Source != final.Source ||
            context.ExpectedAllowed != final.ExpectedAllowed || context.ExecutionId != final.ExecutionId || context.ScenarioId != final.ScenarioId ||
            context.LogicalResource != final.LogicalResource || context.ResourceType != final.ResourceType || context.Rule != final.Rule ||
            context.UnresolvedCleanup != final.UnresolvedCleanup || context.Sequence != final.Sequence ||
            !context.Limitations.SequenceEqual(final.Limitations))
            diagnostics.Add(new("RW_CONTEXT", "reanalysis", "The reanalysis context differs from the validated artifact."));

        var expected = reanalysis.Outcome switch
        {
            ReanalysisOutcome.Calculated when reanalysis.Artifact is not null && reanalysis.CalculatedVerdict is not null =>
                reanalysis.Artifact.OriginalVerdict == reanalysis.CalculatedVerdict ? ReplayComparisonOutcome.Match : ReplayComparisonOutcome.Mismatch,
            ReanalysisOutcome.Unavailable when reanalysis.Artifact is not null && reanalysis.CalculatedVerdict is null =>
                ReplayComparisonOutcome.Unavailable,
            ReanalysisOutcome.InvalidInput when final is null => ReplayComparisonOutcome.InvalidInput,
            _ => (ReplayComparisonOutcome?)null
        };
        if (comparison.Outcome != expected || comparison.ReanalysisOutcome != reanalysis.Outcome ||
            comparison.Artifact != reanalysis.Artifact || comparison.CalculatedVerdict != reanalysis.CalculatedVerdict ||
            !comparison.Diagnostics.SequenceEqual(reanalysis.Diagnostics) || !comparison.Limitations.SequenceEqual(reanalysis.Limitations))
            diagnostics.Add(new("RW_COMPARISON", "comparison", "Comparison disagrees with its reanalysis input."));
        return diagnostics.ToImmutable();
    }

    public ImmutableArray<ArtifactDiagnostic> ValidateReport(ReplayComparisonReport report)
    {
        var diagnostics = ImmutableArray.CreateBuilder<ArtifactDiagnostic>();
        var summary = report.Summary;
        if (!CountsAgree(summary, report.Entries))
            diagnostics.Add(new("RW_TOTAL", "comparison.summary", "Summary counts disagree with submitted entries."));
        if (report.TransitionMatrix.Rows.Sum(row => row.Counts.Sum()) != summary.ComparableCount)
            diagnostics.Add(new("RW_MATRIX", "comparison.transitionMatrix", "Transition totals disagree with comparable counts."));
        var classified = report.Entries.Where(entry => entry.Artifact is not null).ToArray();
        if (!CountsAgree(report.Unclassified, report.Entries.Where(entry => entry.Artifact is null)) ||
            !GroupsAgree(report.ByOperation.Select(group => (group.Operation, group.Summary)), entry => entry.Artifact!.Operation) ||
            !GroupsAgree(report.BySource.Select(group => (group.Source, group.Summary)), entry => entry.Artifact!.Source))
            diagnostics.Add(new("RW_GROUPS", "comparison.groups", "Grouped counts disagree with classified and unclassified entries."));
        return diagnostics.ToImmutable();

        bool GroupsAgree<TKey>(IEnumerable<(TKey Key, ReplayComparisonSummary Summary)> groups,
            Func<ReplayComparisonEntry, TKey> key) where TKey : notnull
        {
            var entries = classified.ToLookup(key);
            var actual = groups.ToArray();
            return actual.Length == entries.Count && actual.Select(group => group.Key).Distinct().Count() == entries.Count &&
                actual.All(group => entries.Contains(group.Key) && CountsAgree(group.Summary, entries[group.Key]));
        }
    }

    private static bool CountsAgree(ReplayComparisonSummary summary, IEnumerable<ReplayComparisonEntry> entries)
    {
        var outcomes = entries.ToLookup(entry => entry.Outcome);
        return summary.TotalSubmittedEntryCount == outcomes.Sum(group => group.Count()) &&
            summary.MatchCount == outcomes[ReplayComparisonOutcome.Match].Count() &&
            summary.MismatchCount == outcomes[ReplayComparisonOutcome.Mismatch].Count() &&
            summary.UnavailableCount == outcomes[ReplayComparisonOutcome.Unavailable].Count() &&
            summary.InvalidInputCount == outcomes[ReplayComparisonOutcome.InvalidInput].Count();
    }
}
