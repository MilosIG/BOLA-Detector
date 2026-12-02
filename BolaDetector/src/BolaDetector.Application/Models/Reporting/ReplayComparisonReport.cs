using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum ReplayComparisonOutcome { Match, Mismatch, Unavailable, InvalidInput }

public sealed record ReplayComparisonEntry(ReanalysisOutcome? ReanalysisOutcome, ReplayComparisonOutcome Outcome,
    ReanalysisArtifactContext? Artifact, FindingVerdict? CalculatedVerdict,
    ImmutableArray<ReanalysisLimitation> Limitations, ImmutableArray<ArtifactDiagnostic> Diagnostics)
{
    public FindingVerdict? OriginalVerdict => Artifact?.OriginalVerdict;
    public bool EvidenceSufficient => Outcome is ReplayComparisonOutcome.Match or ReplayComparisonOutcome.Mismatch;
}

public sealed record ReplayComparisonSummary(int TotalSubmittedEntryCount, int MatchCount, int MismatchCount,
    int UnavailableCount, int InvalidInputCount)
{
    public int ComparableCount => MatchCount + MismatchCount;
    public int ValidReanalysisEntryCount => ComparableCount + UnavailableCount;
    public decimal? VerdictAgreementRate => Ratio(MatchCount, ComparableCount);
    public decimal? VerdictDisagreementRate => Ratio(MismatchCount, ComparableCount);
    public decimal? ReanalysisCoverage => Ratio(ComparableCount, ValidReanalysisEntryCount);
    public decimal? OverallComparableCoverage => Ratio(ComparableCount, TotalSubmittedEntryCount);
    public decimal? OverallMatchingProportion => Ratio(MatchCount, TotalSubmittedEntryCount);

    private static decimal? Ratio(int numerator, int denominator) =>
        denominator == 0 ? null : Math.Round((decimal)numerator / denominator, 6, MidpointRounding.AwayFromZero);
}

public sealed record VerdictTransitionRow(FindingVerdict OriginalVerdict, ImmutableArray<int> Counts);
public sealed record VerdictTransitionMatrix(ImmutableArray<FindingVerdict> CalculatedVerdicts, ImmutableArray<VerdictTransitionRow> Rows);
public sealed record OperationComparisonGroup(AssessmentOperation Operation, ReplayComparisonSummary Summary);
public sealed record SourceComparisonGroup(AssessmentSource Source, ReplayComparisonSummary Summary);

public sealed record ReplayComparisonReport(ImmutableArray<ReplayComparisonEntry> Entries, ReplayComparisonSummary Summary,
    VerdictTransitionMatrix TransitionMatrix, ImmutableArray<OperationComparisonGroup> ByOperation,
    ImmutableArray<SourceComparisonGroup> BySource, ReplayComparisonSummary Unclassified);
