using BolaDetector.Application;
using BolaDetector.Domain;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class ReplayWorkflowConsistencyTests
{
    [Test]
    public void ValidateEntry_DetectsChangedIdentityProvenanceAndComparison()
    {
        var initial = new RecordedEvidenceArtifact(1, "origin", "read", AssessmentOperation.Read, AssessmentSource.Synthetic,
            FindingVerdict.ConfirmedViolation, null, null, null, null, null, false,
            new ArtifactReadEvidence(200, 17, false, null, true, true), null, null, [ArtifactLimitation.SequenceNotRecorded]);
        var final = initial with { Id = "different" };
        var context = new ReanalysisArtifactContext(final.Version, final.Id, final.AssessmentId, final.Operation,
            AssessmentSource.Recorded, final.OriginalVerdict, final.ExpectedAllowed, null, null, null, null, final.Limitations);
        var analysis = new RecordedEvidenceReanalysis(ReanalysisOutcome.Calculated, context, FindingVerdict.ConfirmedViolation,
            [ReanalysisLimitation.PreparedEvidenceOnly], []);
        var comparison = new CompareReplayResults().Compare(analysis);
        var validator = new ValidateReplayWorkflowConsistency();

        Assert.That(validator.ValidateEntry(initial, initial, analysis with
        {
            Artifact = context with { Id = initial.Id, Source = initial.Source }
        }, comparison).Select(item => item.Code), Is.EqualTo(new[] { "RW_COMPARISON" }));
        Assert.That(validator.ValidateEntry(initial, final, analysis, comparison with { CalculatedVerdict = null })
            .Select(item => item.Code), Is.EqualTo(new[] { "RW_IDENTITY", "RW_CONTEXT", "RW_COMPARISON" }));
    }

    [Test]
    public void ValidateReport_DetectsCorruptTotalsMatrixAndUnclassifiedCounts()
    {
        var report = new CompareReplayResults().CompareBatch([]);
        var validator = new ValidateReplayWorkflowConsistency();
        Assert.That(validator.ValidateReport(report), Is.Empty);
        Assert.That(report.Summary.VerdictAgreementRate, Is.Null);

        var inconsistent = report with { Summary = new(1, 1, 0, 0, 0), Unclassified = new(1, 0, 0, 0, 1) };
        Assert.That(validator.ValidateReport(inconsistent).Select(item => item.Code),
            Is.EqualTo(new[] { "RW_TOTAL", "RW_MATRIX", "RW_GROUPS" }));
    }
}
