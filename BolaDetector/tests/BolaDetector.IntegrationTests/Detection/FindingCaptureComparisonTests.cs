using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public partial class MultiIdentityReadSequenceTests
{
    [TestCase("match", FindingCaptureComparisonOutcome.ConsistentEvidence)]
    [TestCase("difference", FindingCaptureComparisonOutcome.DifferentEvidence)]
    [TestCase("missing", FindingCaptureComparisonOutcome.Inconclusive)]
    [TestCase("incomplete", FindingCaptureComparisonOutcome.Inconclusive)]
    [TestCase("execution", FindingCaptureComparisonOutcome.InvalidReference)]
    [TestCase("resource", FindingCaptureComparisonOutcome.InvalidReference)]
    [TestCase("finding", FindingCaptureComparisonOutcome.InvalidReference)]
    public async Task CompareFindingCaptures_RequiresIndependentCompleteEvidence(string mode, FindingCaptureComparisonOutcome outcome)
    {
        var generated = await GenerateFixtureForVerification();
        var verdict = generated.LogicalOnlyCases.Single(item => item.Context == AuthorizationContext.SameOrganizationNonOwner);
        var execution = Guid.NewGuid();
        var id = Guid.NewGuid().ToString("N");
        var original = Capture(execution, id, 200, verified: true);
        var comparison = Capture(mode == "execution" ? execution : Guid.NewGuid(),
            mode == "resource" ? id : Guid.NewGuid().ToString("N"), mode == "difference" ? 403 : 200, mode != "incomplete");
        if (mode == "missing")
            original = original with { Observations = [] };
        var finding = new VulnerabilityFinding(Guid.NewGuid(), execution,
            mode == "finding" ? FindingVerdict.NoViolationObserved : FindingVerdict.ConfirmedViolation, "");
        var verifier = new VerifyControlledAuthorization(new AuthorizationOracle(), new JsonReadEvidenceVerifier(), new());

        var result = new CompareFindingCaptures(verifier).Execute(generated, finding, original, comparison);

        Assert.That(result.Outcome, Is.EqualTo(outcome));
        if (mode == "match")
        {
            Assert.That(result.Original!.Source, Is.EqualTo(AuthorizationEvidenceSource.Synthetic));
            Assert.That(result.Original.ExecutionId, Is.Not.EqualTo(result.Comparison!.ExecutionId));
            Assert.That(result.Original.ResourceId, Is.Not.EqualTo(result.Comparison.ResourceId));
        }

        FixtureReadCapture Capture(Guid executionId, string resourceId, int status, bool verified)
        {
            var org = Guid.Parse("00000000-0000-0000-0000-000000000001");
            var resourceBody = JsonSerializer.Serialize(new { id = resourceId, title = "synthetic comparison" });
            CapturedFixtureRead Observation(string actor, int code, string body, int order) =>
                new("GET", verdict.OperationKey, "alice", org, org, new(executionId, actor, resourceId,
                    new("/documents/" + resourceId, new(code, body.Length, null), body)), order);
            return new(verdict.Id, "alice-document", AuthorizationEvidenceSource.Synthetic,
                [Observation("alice", 200, resourceBody, 1),
                    Observation("bob", status, status == 403 ? "" : verified ? resourceBody : "{}", 2)]);
        }
    }

    [TestCase("preserved", EvidencePreservationStatus.Preserved)]
    [TestCase("finding", EvidencePreservationStatus.InvalidCandidate, EvidencePreservationCriterion.Finding)]
    [TestCase("step", EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.Step)]
    [TestCase("actor", EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.Authorization)]
    [TestCase("owner", EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.Resource)]
    [TestCase("operation", EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.Operation)]
    [TestCase("missing evidence", EvidencePreservationStatus.IncompleteEvidence, EvidencePreservationCriterion.SemanticEvidence)]
    [TestCase("incomplete", EvidencePreservationStatus.IncompleteEvidence, EvidencePreservationCriterion.SemanticEvidence)]
    [TestCase("dependency", EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.Dependency)]
    [TestCase("cleanup order", EvidencePreservationStatus.InvalidCandidate, EvidencePreservationCriterion.Cleanup)]
    [TestCase("policy only", EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.Authorization)]
    [TestCase("redacted", EvidencePreservationStatus.IncompleteEvidence, EvidencePreservationCriterion.SemanticEvidence)]
    [TestCase("different", EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.SemanticEvidence)]
    public async Task AssessEvidencePreservation_ChecksStructureAndSyntheticEvidence(string mode, EvidencePreservationStatus expected,
        EvidencePreservationCriterion criterion = EvidencePreservationCriterion.Finding)
    {
        var generated = await GenerateFixtureForVerification();
        var sequence = generated.Sequence!;
        var policy = generated.LogicalOnlyCases.Single(item => item.Context == AuthorizationContext.SameOrganizationNonOwner);
        var execution = Guid.NewGuid();
        var resourceId = Guid.NewGuid().ToString("N");
        var findingId = Guid.NewGuid();
        var organization = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var body = JsonSerializer.Serialize(new { id = resourceId, title = "synthetic preservation" });
        CapturedFixtureRead Observation(string actor, string response, int order, int status = 200) =>
            new("GET", policy.OperationKey, "alice", organization, organization, new(execution, actor, resourceId,
                new("/documents/" + resourceId, new(status, response.Length, null), response)), order);

        var capture = new FixtureReadCapture(policy.Id, "alice-document", AuthorizationEvidenceSource.Synthetic,
            [Observation("alice", body, 1), Observation("bob", body, 2)]);
        var verifier = new VerifyControlledAuthorization(new AuthorizationOracle(), new JsonReadEvidenceVerifier(), new());
        var assessor = new AssessEvidencePreservation(verifier);
        var prepared = assessor.Prepare(generated, new(findingId, execution, FindingVerdict.ConfirmedViolation, ""), capture);
        Assert.That(prepared.Specification, Is.Not.Null, string.Join(", ", prepared.Assessment.Diagnostics.Select(item => item.Message)));
        var specification = prepared.Specification!;
        var baseline = sequence.Steps.First(step => specification.RequiredStepIds.Contains(step.Id));
        var index = sequence.Steps.IndexOf(baseline);
        var document = sequence.Resources.First(resource => resource.Id == "alice-document");
        var dependent = sequence.Steps.FirstOrDefault(step => !step.DependsOn.IsEmpty);
        var candidate = mode switch
        {
            "preserved" => sequence with
            {
                Steps = [baseline],
                Resources = [document],
                Relationships = []
            },
            "step" => sequence with { Steps = sequence.Steps.RemoveAt(index) },
            "actor" => sequence with { Steps = sequence.Steps.SetItem(index, baseline with { Actor = "bob" }) },
            "owner" => sequence with
            {
                Resources = sequence.Resources.SetItem(sequence.Resources.IndexOf(document), document with { Owner = "bob" })
            },
            "operation" => sequence with { Steps = sequence.Steps.SetItem(index, baseline with { OperationKey = "" }) },
            "dependency" when dependent is not null => sequence with
            {
                Steps = sequence.Steps.SetItem(sequence.Steps.IndexOf(dependent), dependent with { DependsOn = [] })
            },
            "cleanup order" => sequence with { Resources = [.. sequence.Resources.Reverse()] },
            "policy only" => sequence with { Steps = sequence.Steps.SetItem(index, baseline with { Mode = IdentityReadMode.PolicyOnly }) },
            _ => sequence
        };
        var supplied = mode switch
        {
            "incomplete" => capture with { Observations = [Observation("alice", body, 1), Observation("bob", "{}", 2)] },
            "different" => capture with { Observations = [Observation("alice", body, 1), Observation("bob", "", 2, 403)] },
            "missing evidence" => null,
            _ => capture
        };
        var redacted = verifier.PrepareRedactedCapture(generated, capture, new("test", "test", "1"), DateTimeOffset.UnixEpoch);
        EvidencePreservationAssessment Assess() => mode == "redacted"
            ? assessor.ReviewRedacted(specification, findingId, candidate, redacted!)
            : assessor.Execute(specification, mode == "finding" ? Guid.Empty : findingId, candidate, supplied);

        var assessment = Assess();
        Assert.That(assessment.Status, Is.EqualTo(expected), string.Join(", ", assessment.Diagnostics.Select(item => item.Message)));
        Assert.That(assessment.Diagnostics, Is.EqualTo(Assess().Diagnostics));
        if (expected != EvidencePreservationStatus.Preserved)
            Assert.That(assessment.Diagnostics.Select(item => item.Criterion), Does.Contain(criterion));
    }
}
