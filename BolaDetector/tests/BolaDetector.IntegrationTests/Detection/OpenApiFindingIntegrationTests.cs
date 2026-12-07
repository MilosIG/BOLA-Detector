using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public sealed class OpenApiFindingIntegrationTests
{
    private static readonly VerifyControlledAuthorization Verifier = new(new AuthorizationOracle(), new JsonReadEvidenceVerifier(), new());
    private static readonly AssessOpenApiFinding Assessor = new(Verifier);

    [TestCase("matching", OpenApiFindingCorrespondence.Verified)]
    [TestCase("resource", OpenApiFindingCorrespondence.Inconsistent)]
    [TestCase("rule", OpenApiFindingCorrespondence.Inconsistent)]
    [TestCase("execution", OpenApiFindingCorrespondence.Inconsistent)]
    [TestCase("ambiguous", OpenApiFindingCorrespondence.Inconsistent)]
    [TestCase("missing", OpenApiFindingCorrespondence.Missing)]
    [TestCase("incomplete", OpenApiFindingCorrespondence.IncompleteEvidence)]
    public async Task ConfiguredEvidence_RequiresUnambiguousConsistentMetadata(string fault, OpenApiFindingCorrespondence outcome)
    {
        var generation = await MultiIdentityReadSequenceTests.GenerateFixtureForVerification();
        var workflow = generation.Workflow!;
        var plan = workflow.Plan!.Cases.Single(item => item.Context == AuthorizationContext.CrossOrganization);
        var resourceId = Guid.NewGuid().ToString("N");
        var owner = new ReadSequenceActor("alice", Guid.NewGuid(), Guid.NewGuid());
        var actor = new ReadSequenceActor("carol", Guid.NewGuid(), Guid.NewGuid());
        var executionId = Guid.NewGuid();
        var finding = new VulnerabilityFinding(Guid.NewGuid(), executionId, FindingVerdict.ConfirmedViolation, "Fixture finding");
        var trace = new DetectionExecutionTrace(executionId, Guid.NewGuid(), ExecutionStatus.Completed, finding,
            new("configured-read", "GET", "/documents/{id}"), new(resourceId, owner.Id, owner.OrganizationId, plan.ResourceType),
            actor, owner, plan.Rule, new(true, true, "fixture"));
        var result = new ScenarioResult("Configured fixture", actor.Name, resourceId, "GET", "/documents/" + resourceId,
            false, new(200, 20, null), finding.Verdict, finding.Description, "Fixture");
        result = result with
        {
            ExecutionTrace = fault switch
            {
                "resource" => trace with { Resource = trace.Resource! with { Id = "different" } },
                "rule" => trace with { Rule = plan.Rule with { RequireOwner = !plan.Rule.RequireOwner } },
                "execution" => trace with { ExecutionId = Guid.NewGuid() },
                "missing" => null,
                "incomplete" => trace with { Evidence = null },
                _ => trace
            }
        };
        if (fault == "ambiguous")
            workflow = workflow with { Mapping = workflow.Mapping! with { Operations = workflow.Mapping.Operations.Add(workflow.Mapping.Operations[0]) } };

        var assessed = Assessor.FromConfigured(workflow, result);

        Assert.That(assessed.Correspondence, Is.EqualTo(outcome));
        Assert.That(JsonSerializer.Serialize(Assessor.FromConfigured(workflow, result)), Is.EqualTo(JsonSerializer.Serialize(assessed)));
        if (outcome == OpenApiFindingCorrespondence.Verified)
        {
            Assert.That(assessed.OperationKey, Is.EqualTo(plan.OperationKey));
            Assert.That(assessed.VerificationCaseId, Is.EqualTo(plan.Id));
            Assert.That(assessed.Evidence.FindingId, Is.EqualTo(finding.Id));
            Assert.That(assessed.Evidence.Source, Is.EqualTo(AuthorizationEvidenceSource.ConfiguredRuntime));
            var oracle = new AuthorizationOracle();
            var analysis = new RunUnifiedDetectionAnalysis(new(oracle, new JsonRecordedWriteEvidencePreparer()), new(oracle));
            var report = analysis.Execute("configured", [new ReadAssessmentInput("read", result, AssessmentSource.ReadExecution)]);
            var sections = new UnifiedReportSections { OpenApi = workflow, Correspondence = [new("read", assessed)] };
            Assert.That(RunUnifiedDetectionAnalysis.Compose("linked", report.Assessments, sections).Coverage.UniqueFindings, Is.EqualTo(1));
            var wrongResource = assessed with { Evidence = assessed.Evidence with { ResourceId = "unrelated" } };
            Assert.Throws<ArgumentException>(() => RunUnifiedDetectionAnalysis.Compose("linked", report.Assessments,
                sections with { Correspondence = [new("read", wrongResource)] }));
        }
    }

    [Test]
    public async Task RecordedCaptureAndLogicalPlan_PreserveEvidenceBoundaries()
    {
        var generation = await MultiIdentityReadSequenceTests.GenerateFixtureForVerification();
        var planned = generation.Steps.First(item => item.OpenApiOperation is not null);
        var actor = planned.Actor;
        var operation = planned.OpenApiOperation!;
        var execution = Guid.NewGuid();
        var resource = Guid.NewGuid().ToString("N");
        var body = JsonSerializer.Serialize(new { id = resource, title = "Fixture" });
        var observation = new FixtureReadObservation(execution, actor.Name, resource,
            new(operation.Operation.Path.Replace("{id}", resource, StringComparison.Ordinal), new(200, body.Length, null), body));
        CapturedFixtureRead Capture(int order) => new("GET", operation.Case.OperationKey, actor.Name,
            actor.OrganizationId, actor.OrganizationId, observation, order);
        var captured = new FixtureReadCapture(operation.Case.Id,
            generation.Sequence!.Steps.Single(step => step.Id == planned.StepId).Resource,
            AuthorizationEvidenceSource.ControlledIntegrationTest, [Capture(1), Capture(2)]);
        var matching = Assessor.FromCapture(generation, captured);
        var mismatched = Assessor.FromCapture(generation, captured with
        {
            Observations = captured.Observations.SetItem(1, Capture(2) with { Observation = observation with { ExecutionId = Guid.NewGuid() } })
        });
        var payload = Verifier.PrepareRedactedCapture(generation, captured, new("fixture", "integration-test", "1"), DateTimeOffset.UnixEpoch);
        Assert.That(payload, Is.Not.Null);
        var recorded = Assessor.FromRecorded(generation, payload!);
        var logical = Assessor.FromExecution(generation, null).Where(item => item.Evidence.ExpectedAllowed == false).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(matching.Correspondence, Is.EqualTo(OpenApiFindingCorrespondence.Verified));
            Assert.That(matching.Evidence.Source, Is.EqualTo(AuthorizationEvidenceSource.ControlledIntegrationTest));
            Assert.That(mismatched.Correspondence, Is.EqualTo(OpenApiFindingCorrespondence.Inconsistent));
            Assert.That(recorded.Correspondence, Is.EqualTo(OpenApiFindingCorrespondence.Verified));
            Assert.That(recorded.Evidence.Source, Is.EqualTo(AuthorizationEvidenceSource.Recorded));
            Assert.That(recorded.Evidence.CaptureComparison, Is.Not.Null);
            Assert.That(recorded.Evidence.FindingId, Is.Null);
            Assert.That(logical, Is.Not.Empty);
            Assert.That(logical.All(item => item.Correspondence == OpenApiFindingCorrespondence.Unexecuted &&
                item.Evidence.ExecutionId is null && item.Evidence.Verdict is null && item.Evidence.Observation is null), Is.True);
        });
    }
}
