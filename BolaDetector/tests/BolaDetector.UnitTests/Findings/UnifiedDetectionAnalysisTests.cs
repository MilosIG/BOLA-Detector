using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class UnifiedDetectionAnalysisTests
{
    private static readonly ScenarioResult Read = new("Read", "owner", "document", "GET", "/documents/document",
        true, new(200, 40, null), FindingVerdict.NoViolationObserved, "Authorized read.", "Existing evidence summary.");

    [Test]
    public void Execute_PreservesReadAndMutationEvidenceAndGroupsByProvenance()
    {
        var actor = new TestIdentity(Guid.NewGuid(), Guid.NewGuid(), "member", "");
        var scope = new WriteObservationScope(Guid.NewGuid(), "logical", new("actual", actor.Id, actor.OrganizationId, "document"), null);
        var write = new RecordedWriteOperation(scope, actor, new("document", "write", true, true), 2, 204, false);
        var before = new ScopedWriteObservation(scope, 1, new("actual", """{"title":1}""", true));
        var after = new ScopedWriteObservation(scope, 3, new("actual", """{"title":2}""", true));
        var delete = new RecordedDeleteOperation(scope, actor, new("document", "delete", true, true), 2, 204, true);
        var scenarioId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var inputs = new List<DetectionAssessmentInput>
        {
            new DeleteAssessmentInput("delete", delete, null, null),
            new ReadAssessmentInput("read", Read, AssessmentSource.ReadExecution, scenarioId, executionId),
            new WriteAssessmentInput("write", write, before, after, "title", "2", Synthetic: true)
        };
        var workflow = CreateWorkflow();

        var report = workflow.Execute("mixed", inputs);
        inputs.Clear();
        var other = workflow.Execute("independent", [new ReadAssessmentInput("read", Read, AssessmentSource.Synthetic)]);

        Assert.That(report.Assessments.Select(item => item.Operation), Is.EqualTo(new[] { AssessmentOperation.Delete, AssessmentOperation.Read, AssessmentOperation.Write }));
        Assert.That(report.Counts.Select(item => item.Operation), Is.EqualTo(new[] { AssessmentOperation.Read, AssessmentOperation.Write, AssessmentOperation.Delete }));
        Assert.That(report.Counts.Select(item => item.Source), Is.EqualTo(new[] { AssessmentSource.ReadExecution, AssessmentSource.Synthetic, AssessmentSource.Recorded }));
        Assert.That(report.Assessments[1].Read, Is.SameAs(Read));
        Assert.That(report.Assessments[1].Finding.Evidence, Is.EqualTo(Read.Evidence));
        Assert.That(report.Assessments[1].ScenarioId, Is.EqualTo(scenarioId));
        Assert.That(report.Assessments[1].ExecutionId, Is.EqualTo(executionId));
        Assert.That(report.Assessments[2].Write!.StateEvidence, Is.EqualTo(RecordedWriteEvidence.IntendedChange));
        Assert.That(report.Assessments[2].EvidenceIssue, Is.EqualTo(WriteEvidenceIssue.AttributionUncertain));
        Assert.That(report.Assessments[2].Finding.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
        Assert.That(report.Assessments[2].Scope, Is.EqualTo(scope));
        Assert.That(report.Assessments[0].Delete!.ResultingState, Is.EqualTo(DeleteResultingState.Unavailable));
        Assert.That(report.Assessments[0].EvidenceIssue, Is.EqualTo(WriteEvidenceIssue.MissingObservation));
        Assert.That(other.Total, Is.EqualTo(1));
        Assert.That(report.Total, Is.EqualTo(3));
    }

    [TestCase("empty")]
    [TestCase("duplicate")]
    [TestCase("unsupported")]
    [TestCase("wrong-method")]
    [TestCase("wrong-source")]
    [TestCase("missing-read")]
    public void Execute_RejectsInvalidBatchesAndIncompatibleReadResults(string fault)
    {
        var valid = new ReadAssessmentInput("read", Read, AssessmentSource.Recorded);
        DetectionAssessmentInput[] inputs = fault switch
        {
            "empty" => [],
            "duplicate" => [valid, valid],
            "unsupported" => [new UnsupportedInput("other")],
            "wrong-method" => [valid with { Result = Read with { Method = "DELETE" } }],
            "wrong-source" => [valid with { Source = AssessmentSource.AuthorizedHttpLifecycle }],
            _ => [valid with { Result = null! }]
        };

        Assert.Throws<ArgumentException>(() => CreateWorkflow().Execute("report", inputs));
    }

    private static RunUnifiedDetectionAnalysis CreateWorkflow()
    {
        var oracle = new AuthorizationOracle();
        return new(new(oracle, new JsonRecordedWriteEvidencePreparer()), new(oracle));
    }

    private sealed record UnsupportedInput(string Id) : DetectionAssessmentInput(Id);
}
