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
}
