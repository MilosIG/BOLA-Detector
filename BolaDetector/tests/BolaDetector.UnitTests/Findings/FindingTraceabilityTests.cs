using BolaDetector.Application;
using BolaDetector.Domain;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class FindingTraceabilityTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void FromFinding_PreservesOnlyConsistentHistoricalFindingIdentity(bool consistent)
    {
        var executionId = Guid.NewGuid();
        var scenarioId = Guid.NewGuid();
        var finding = new VulnerabilityFinding(Guid.NewGuid(), consistent ? executionId : Guid.NewGuid(),
            FindingVerdict.ConfirmedViolation, "Historical observation.");
        var execution = new TestExecution(executionId, scenarioId, ExecutionStatus.Completed, DateTimeOffset.UnixEpoch)
        {
            Finding = finding,
            Result = new("historical", "actor", "resource", "GET", "/fixture/resource", false,
                new(200, 10, null), FindingVerdict.ConfirmedViolation, "Recorded", "Recorded")
        };

        var trace = new TraceFindingEvidence().FromFinding(execution);

        Assert.That(trace.FindingId, Is.EqualTo(consistent ? finding.Id : (Guid?)null));
        Assert.That(trace.ExecutionId, Is.EqualTo(executionId));
        Assert.That(trace.ScenarioId, Is.EqualTo(scenarioId));
        Assert.That(trace.Diagnostics.Select(item => item.Code), Does.Contain("FT_HISTORICAL"));
        Assert.That(trace.Diagnostics.Any(item => item.Code == "FT_FINDING"), Is.EqualTo(!consistent));
    }

    [Test]
    public void FromRecorded_RetainsArtifactWithoutInventingExecutionIdentity()
    {
        var artifact = new RecordedEvidenceArtifact(1, "historical-id", "historical-assessment", AssessmentOperation.Read,
            AssessmentSource.Recorded, FindingVerdict.LimitedVerification, null, null, null, null, null, null,
            new ArtifactReadEvidence(null, 0, true, null, null, null), null, null, [ArtifactLimitation.MissingExecutionScope]);

        var trace = new TraceFindingEvidence().FromRecorded(artifact);

        Assert.That(trace.Artifact, Is.SameAs(artifact));
        Assert.That(trace.ExecutionId, Is.Null);
        Assert.That(trace.FindingId, Is.Null);
        Assert.That(trace.Diagnostics.Single().Code, Is.EqualTo("FT_HISTORICAL"));
    }
}
