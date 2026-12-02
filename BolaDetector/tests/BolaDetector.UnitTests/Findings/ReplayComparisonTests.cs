using BolaDetector.Application;
using BolaDetector.Domain;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class ReplayComparisonTests
{
    private static readonly ReanalysisArtifactContext Context = new(1, "fixture-id", "assessment",
        AssessmentOperation.Read, AssessmentSource.Synthetic, FindingVerdict.ConfirmedViolation, false,
        null, null, null, null, [ArtifactLimitation.SequenceNotRecorded]);

    [TestCase(FindingVerdict.LimitedVerification, FindingVerdict.LimitedVerification, ReplayComparisonOutcome.Match)]
    [TestCase(FindingVerdict.ConfirmedViolation, FindingVerdict.PotentialViolation, ReplayComparisonOutcome.Mismatch)]
    public void Compare_PreservesVerdictsAndContext(FindingVerdict original, FindingVerdict calculated, ReplayComparisonOutcome expected)
    {
        var source = Calculated(Context with { OriginalVerdict = original }, calculated);
        var result = new CompareReplayResults().Compare(source);
        Assert.That(result.Outcome, Is.EqualTo(expected));
        Assert.That(result.OriginalVerdict, Is.EqualTo(original));
        Assert.That(result.CalculatedVerdict, Is.EqualTo(calculated));
        Assert.That(result.Artifact, Is.SameAs(source.Artifact));
        Assert.That(result.Artifact!.Source, Is.EqualTo(AssessmentSource.Synthetic));
        Assert.That(result.Limitations, Is.EqualTo(source.Limitations));
        Assert.That(source.CalculatedVerdict, Is.EqualTo(calculated));
    }

    [Test]
    public void Batch_ReconcilesMetricsTransitionsGroupsAndRepeatedSubmissions()
    {
        var mismatch = Calculated(Context, FindingVerdict.PotentialViolation);
        var match = Calculated(Context with
        {
            Id = "recorded-id",
            Operation = AssessmentOperation.Delete,
            Source = AssessmentSource.Recorded,
            OriginalVerdict = FindingVerdict.LimitedVerification
        }, FindingVerdict.LimitedVerification);
        var inputs = new[] { mismatch, Unavailable(), Invalid(), match, match };
        var comparison = new CompareReplayResults();
        var result = comparison.CompareBatch(inputs);
        var summary = result.Summary;
        Assert.That(summary, Is.EqualTo(new ReplayComparisonSummary(5, 2, 1, 1, 1)));
        Assert.That(summary.ValidReanalysisEntryCount, Is.EqualTo(4));
        Assert.That(summary.ComparableCount, Is.EqualTo(3));
        Assert.That(summary.VerdictAgreementRate, Is.EqualTo(0.666667m));
        Assert.That(summary.VerdictDisagreementRate, Is.EqualTo(0.333333m));
        Assert.That(summary.ReanalysisCoverage, Is.EqualTo(0.75m));
        Assert.That(summary.OverallComparableCoverage, Is.EqualTo(0.6m));
        Assert.That(summary.OverallMatchingProportion, Is.EqualTo(0.4m));
        Assert.That(result.Entries.Select(item => item.Outcome), Is.EqualTo(new[]
        {
            ReplayComparisonOutcome.Mismatch, ReplayComparisonOutcome.Unavailable, ReplayComparisonOutcome.InvalidInput,
            ReplayComparisonOutcome.Match, ReplayComparisonOutcome.Match
        }));
        Assert.That(result.Entries[1].Diagnostics.Single().Code, Is.EqualTo("RE_INPUT_MISSING"));
        Assert.That(result.Entries[1].Limitations, Does.Contain(ReanalysisLimitation.ClassifierInputsMissing));
        Assert.That(result.Entries[2].Diagnostics.Single().Code, Is.EqualTo("RA_ID"));
        Assert.That(result.TransitionMatrix.CalculatedVerdicts, Is.EqualTo(Enum.GetValues<FindingVerdict>()));
        Assert.That(result.TransitionMatrix.Rows.Select(row => row.OriginalVerdict), Is.EqualTo(Enum.GetValues<FindingVerdict>()));
        Assert.That(result.TransitionMatrix.Rows.SelectMany(row => row.Counts), Is.EqualTo(new[]
        {
            0, 0, 0, 0,
            0, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 0, 2
        }));
        Assert.That(result.ByOperation.Select(group => group.Summary.TotalSubmittedEntryCount), Is.EqualTo(new[] { 2, 2 }));
        Assert.That(result.BySource.Select(group => group.Source), Is.EqualTo(new[] { AssessmentSource.Synthetic, AssessmentSource.Recorded }));
        Assert.That(result.BySource.Select(group => group.Summary.TotalSubmittedEntryCount), Is.EqualTo(new[] { 2, 2 }));
        Assert.That(result.Unclassified, Is.EqualTo(new ReplayComparisonSummary(1, 0, 0, 0, 1)));
        Assert.That(comparison.CompareBatch(inputs).Entries, Is.EqualTo(result.Entries));
    }

    [TestCase(0, 0, null)]
    [TestCase(1, 0, 0)]
    [TestCase(0, 1, null)]
    public void Batch_RepresentsUndefinedRatesWhenDenominatorsAreZero(int unavailable, int invalid, int? expectedCoverage)
    {
        var batch = new CompareReplayResults().CompareBatch(Enumerable.Repeat(Unavailable(), unavailable)
            .Concat(Enumerable.Repeat(Invalid(), invalid)));
        Assert.That(batch.Summary.VerdictAgreementRate, Is.Null);
        Assert.That(batch.Summary.VerdictDisagreementRate, Is.Null);
        Assert.That(batch.Summary.ReanalysisCoverage, Is.EqualTo((decimal?)expectedCoverage));
        Assert.That(batch.Summary.OverallComparableCoverage, Is.EqualTo(unavailable + invalid == 0 ? (decimal?)null : 0m));
        Assert.That(batch.TransitionMatrix.Rows.SelectMany(row => row.Counts), Is.All.Zero);
    }

    [Test]
    public void Compare_RejectsInconsistentEnvelopesSeparatelyFromInvalidArtifacts()
    {
        var comparison = new CompareReplayResults();
        var malformed = new RecordedEvidenceReanalysis(ReanalysisOutcome.Unavailable, Context, FindingVerdict.ConfirmedViolation,
            [ReanalysisLimitation.PreparedEvidenceOnly], [new("RE_INPUT_MISSING", "evidence", "Missing comparison.")]);
        var result = comparison.Compare(malformed);
        Assert.That(result.Outcome, Is.EqualTo(ReplayComparisonOutcome.InvalidInput));
        Assert.That(result.Artifact, Is.Null);
        Assert.That(result.CalculatedVerdict, Is.Null);
        Assert.That(result.Diagnostics.Select(item => item.Code), Is.EqualTo(new[] { "RE_INPUT_MISSING", "RC_INCONSISTENT" }));
        Assert.That(comparison.Compare(Invalid()).Diagnostics.Single().Code, Is.EqualTo("RA_ID"));
        Assert.That(comparison.Compare(null).Diagnostics.Single().Code, Is.EqualTo("RC_INCONSISTENT"));
        Assert.That(comparison.Compare(Calculated(Context, (FindingVerdict)999)).Diagnostics.Single().Code, Is.EqualTo("RC_INCONSISTENT"));
        Assert.That(comparison.Compare(malformed with { Outcome = ReanalysisOutcome.Calculated, CalculatedVerdict = null })
            .Diagnostics.Last().Code, Is.EqualTo("RC_INCONSISTENT"));
    }

    private static RecordedEvidenceReanalysis Calculated(ReanalysisArtifactContext context, FindingVerdict verdict) =>
        new(ReanalysisOutcome.Calculated, context, verdict, [ReanalysisLimitation.PreparedEvidenceOnly], []);

    private static RecordedEvidenceReanalysis Unavailable() =>
        new(ReanalysisOutcome.Unavailable, Context, null,
            [ReanalysisLimitation.PreparedEvidenceOnly, ReanalysisLimitation.ClassifierInputsMissing],
            [new("RE_INPUT_MISSING", "evidence", "Missing comparison.")]);

    private static RecordedEvidenceReanalysis Invalid() =>
        new(ReanalysisOutcome.InvalidInput, null, null, [], [new("RA_ID", "id", "Invalid artifact identity.")]);
}
