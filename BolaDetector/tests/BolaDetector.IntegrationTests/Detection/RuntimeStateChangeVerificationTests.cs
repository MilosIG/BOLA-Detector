using System.Net;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public partial class MultiIdentityReadSequenceTests
{
    [Test]
    public async Task StateVerification_DoesNotSubstituteCleanupForAnUnsuccessfulDelete()
    {
        var generated = await GenerateFixtureForVerification();
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var cancellation = new CancellationTokenSource();
        using var client = factory.CreateDefaultClient(new MutationHandler("still-present", cancellation));
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().AddUnifiedDetectionAnalysis().BuildServiceProvider();
        var oracle = new AuthorizationOracle();
        var credentials = new Credentials(false);
        var sessions = new LocalHttpRelatedResourceSessions(client, credentials);
        var analysis = provider.GetRequiredService<RunUnifiedDetectionAnalysis>();
        var runner = new RunMultiIdentityReadSequence(provider.GetRequiredService<ValidateOpenApiWorkflow>(),
            new RelatedResourceSequenceExecutor(sessions, sessions), oracle,
            new HttpScenarioRequestExecutor(client, credentials, new()), new JsonReadEvidenceVerifier(), analysis);

        var result = await runner.ExecuteGeneratedAsync(generated);
        var verifier = new VerifyControlledAuthorization(oracle, new JsonReadEvidenceVerifier(), new(), analysis);
        var verification = verifier.FromExecution(generated, result).Single(item => item.OperationType == AssessmentOperation.Delete);

        Assert.That(result.Outcome, Is.EqualTo(OpenApiLifecycleReadOutcome.Incomplete));
        Assert.That(verification.Outcome, Is.EqualTo(AuthorizationVerificationOutcome.Limited));
        Assert.That(verification.Delete!.ResultingState, Is.EqualTo(DeleteResultingState.Present));
        Assert.That(verification.StateChangeCoverage, Is.EqualTo(StateChangeEvidenceCoverage.CompleteAuthorizedRuntime));
        Assert.That(verification.Cleanup, Is.EqualTo(ResourceCleanupStatus.Completed));
        var window = verification.MutationOrders!;
        Assert.That(result.Lifecycle!.Events[window.After - 1].Operation, Is.EqualTo("VerifyAbsent"));
        Assert.That(result.Lifecycle.Events.Any(item => item.Resource == verification.LogicalResource &&
            item.Operation == "CleanupVerifyAbsent" && item.Outcome == "Absent" && item.Order > window.After), Is.True);
        Assert.That(result.Lifecycle.HasUnresolvedCleanup, Is.False);

        var after = result.Lifecycle.Events[window.After - 1];
        var changedOutcome = result with
        {
            Lifecycle = result.Lifecycle with { Events = result.Lifecycle.Events.SetItem(window.After - 1, after with { Outcome = "Absent" }) }
        };
        var inconsistent = verifier.FromExecution(generated, changedOutcome).Single(item => item.OperationType == AssessmentOperation.Delete);
        Assert.That(inconsistent.StateChangeCoverage, Is.EqualTo(StateChangeEvidenceCoverage.Inconsistent));
        Assert.That(inconsistent.Delete, Is.Null);
        Assert.That(inconsistent.MutationObservations, Is.Null);

        var wrongExecution = result with { Lifecycle = result.Lifecycle with { ExecutionId = Guid.NewGuid() } };
        var rejected = verifier.FromExecution(generated, wrongExecution).Single(item => item.OperationType == AssessmentOperation.Delete);
        Assert.That(rejected.Outcome, Is.EqualTo(AuthorizationVerificationOutcome.Limited));
        Assert.That(rejected.Delete, Is.Null);
        Assert.That(rejected.OccurrenceId, Is.Null);
    }

    [TestCase("enforced", AuthorizationVerificationOutcome.Enforced)]
    [TestCase("changed", AuthorizationVerificationOutcome.ConfirmedViolation)]
    [TestCase("missing-before", AuthorizationVerificationOutcome.Limited)]
    [TestCase("missing-after", AuthorizationVerificationOutcome.Limited)]
    [TestCase("wrong-order", AuthorizationVerificationOutcome.Limited)]
    [TestCase("uncertain", AuthorizationVerificationOutcome.Limited)]
    public void PreparedDelete_UsesScopedEvidenceAndRetainsItsSyntheticSource(string mode, AuthorizationVerificationOutcome expected)
    {
        using var provider = new ServiceCollection().AddUnifiedDetectionAnalysis().BuildServiceProvider();
        var oracle = new AuthorizationOracle();
        var verifier = new VerifyControlledAuthorization(oracle, new JsonReadEvidenceVerifier(), new(),
            provider.GetRequiredService<RunUnifiedDetectionAnalysis>());
        var organization = Guid.NewGuid();
        var actor = new TestIdentity(Guid.NewGuid(), organization, "member", "env:BOB_TEST_USER");
        var scope = new WriteObservationScope(Guid.NewGuid(), "attachment",
            new("fixture-attachment", Guid.NewGuid(), organization, "attachment"), "fixture-parent");
        var operation = new RecordedDeleteOperation(scope, actor, new("attachment", "delete", true, true), 2,
            mode == "enforced" ? 403 : 204, mode != "uncertain");
        var before = new ScopedDeleteObservation(scope, 1, ResourceAvailability.Present, DeleteObservationAuthority.IndependentAuthorizedObserver);
        var after = new ScopedDeleteObservation(scope, mode == "wrong-order" ? 1 : 3,
            mode == "enforced" ? ResourceAvailability.Present : ResourceAvailability.Absent, DeleteObservationAuthority.IndependentAuthorizedObserver);

        var result = verifier.FromPrepared(new DeleteAssessmentInput("fixture", operation,
            mode == "missing-before" ? null : before, mode == "missing-after" ? null : after, Synthetic: true));

        Assert.That(result.Source, Is.EqualTo(AuthorizationEvidenceSource.Synthetic));
        Assert.That(result.Outcome, Is.EqualTo(expected));
        Assert.That(result.Assessment.ExpectedAllowed, Is.False);
        Assert.That(result.Context, Is.EqualTo(AuthorizationContext.SameOrganizationNonOwner));
        Assert.That(result.EvidenceStatus, Is.EqualTo(expected == AuthorizationVerificationOutcome.Limited
            ? TraceEvidenceStatus.Incomplete : TraceEvidenceStatus.Complete));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PreparedWrite_RejectsAnUnrelatedResourceSnapshot(bool wrongResource)
    {
        using var provider = new ServiceCollection().AddUnifiedDetectionAnalysis().BuildServiceProvider();
        var oracle = new AuthorizationOracle();
        var verifier = new VerifyControlledAuthorization(oracle, new JsonReadEvidenceVerifier(), new(),
            provider.GetRequiredService<RunUnifiedDetectionAnalysis>());
        var organization = Guid.NewGuid();
        var actor = new TestIdentity(Guid.NewGuid(), organization, "member", "env:BOB_TEST_USER");
        var scope = new WriteObservationScope(Guid.NewGuid(), "attachment",
            new("attachment", Guid.NewGuid(), organization, "attachment"), "parent");
        var operation = new RecordedWriteOperation(scope, actor, new("attachment", "write", true, true), 2, 204, true);
        var before = new ScopedWriteObservation(scope, 1, new("attachment", """{"id":"attachment","value":1}""", true));
        var id = wrongResource ? "other" : "attachment";
        var after = new ScopedWriteObservation(scope, 3, new(id,
            System.Text.Json.JsonSerializer.Serialize(new { id, value = 2 }), true));

        var result = verifier.FromPrepared(new WriteAssessmentInput("fixture", operation, before, after, "value", "2"));

        Assert.That(result.Source, Is.EqualTo(AuthorizationEvidenceSource.Recorded));
        Assert.That(result.Outcome, Is.EqualTo(wrongResource ? AuthorizationVerificationOutcome.Limited :
            AuthorizationVerificationOutcome.ConfirmedViolation));
        Assert.That(result.Assessment.ExpectedAllowed, Is.False);
        Assert.That(result.Coverage, Is.EqualTo(wrongResource ? StateChangeEvidenceCoverage.Inconsistent :
            StateChangeEvidenceCoverage.CompleteRecorded));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PreparedWrite_RejectsTheAvailableObservationWhenItsPartnerIsMissing(bool wrongExecution)
    {
        var oracle = new AuthorizationOracle();
        using var provider = new ServiceCollection().AddUnifiedDetectionAnalysis().BuildServiceProvider();
        var verifier = new VerifyControlledAuthorization(oracle, new JsonReadEvidenceVerifier(), new(),
            provider.GetRequiredService<RunUnifiedDetectionAnalysis>());
        var organization = Guid.NewGuid();
        var actor = new TestIdentity(Guid.NewGuid(), organization, "member", "env:BOB_TEST_USER");
        var scope = new WriteObservationScope(Guid.NewGuid(), "attachment",
            new("fixture-attachment", actor.Id, organization, "attachment"), "fixture-parent");
        var operation = new RecordedWriteOperation(scope, actor, new("attachment", "write", true, true), 2, 204, true);
        var before = wrongExecution
            ? new ScopedWriteObservation(scope with { ExecutionId = Guid.NewGuid() }, 1, new(scope.Resource.Id, "{}", true))
            : new ScopedWriteObservation(scope, 1, new("unrelated-resource", "{}", true));
        var assessment = verifier.FromPrepared(new WriteAssessmentInput("fixture", operation, before, null, "value", "2"));

        Assert.That(assessment.Coverage, Is.EqualTo(StateChangeEvidenceCoverage.Inconsistent));
        Assert.That(assessment.Assessment.EvidenceIssue, Is.EqualTo(WriteEvidenceIssue.ContextMismatch));
        Assert.That(assessment.Outcome, Is.EqualTo(AuthorizationVerificationOutcome.Limited));
    }
}
