using System.Net;
using BolaDetector.Application;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public partial class MultiIdentityReadSequenceTests
{
    [Test]
    public async Task Trace_RejectsCrossStageDriftInACompletedRuntimeExecution()
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var client = factory.CreateClient();
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().AddUnifiedDetectionAnalysis().BuildServiceProvider();
        var credentials = new Credentials(false);
        var sessions = new LocalHttpRelatedResourceSessions(client, credentials);
        var runner = new RunMultiIdentityReadSequence(provider.GetRequiredService<ValidateOpenApiWorkflow>(),
            new RelatedResourceSequenceExecutor(sessions, sessions), new AuthorizationOracle(),
            new HttpScenarioRequestExecutor(client, credentials, new()), new JsonReadEvidenceVerifier(),
            provider.GetRequiredService<RunUnifiedDetectionAnalysis>());
        var tracer = new TraceFindingEvidence();
        var original = await Run(runner, await LoadRuntimeSequence());
        var valid = tracer.FromRuntime("fixture", original);
        Assert.That(valid.Complete, Is.True, string.Join(", ", valid.Diagnostics.Select(item => item.Code)));

        var missingUnified = tracer.FromRuntime("fixture", original with { RuntimeAnalysis = null });
        Assert.That(missingUnified.Complete, Is.False);
        Assert.That(missingUnified.Diagnostics.Select(item => item.Code), Does.Contain("FT_UNIFIED"));

        var write = original.Steps.Single(step => step.Step.Operation == AssessmentOperation.Write);
        var delete = original.Steps.Single(step => step.Step.Operation == AssessmentOperation.Delete);
        var forged = delete.RuntimeEvidence! with
        {
            MutationOrders = delete.RuntimeEvidence!.MutationOrders! with { Before = write.RuntimeEvidence!.MutationOrders!.After }
        };
        var shiftedWindow = tracer.FromRuntime("fixture", original with
        {
            Steps = original.Steps.SetItem(delete.Order - 1, delete with { RuntimeEvidence = forged })
        });
        Assert.That(shiftedWindow.Complete, Is.False);
        Assert.That(shiftedWindow.Diagnostics.Any(item => item.Code == "FT_EVIDENCE" && item.StepId == delete.Step.Id), Is.True);

        var invalidPrerequisite = tracer.FromRuntime("fixture", original with
        {
            Steps = original.Steps.SetItem(write.Order - 1, write with { Outcome = IdentityReadOutcome.Failed })
        });
        Assert.That(invalidPrerequisite.Complete, Is.False);
        Assert.That(invalidPrerequisite.Diagnostics.Any(item => item.Code == "FT_PREREQUISITE" && item.StepId == delete.Step.Id), Is.True);

        var lifecycle = original.Lifecycle!;
        var parentAbsent = lifecycle.Events.Single(item => item.Resource == "alice-document" && item.Operation == "CleanupVerifyAbsent");
        var childAbsent = lifecycle.Events.Single(item => item.Resource == "alice-attachment" && item.Operation == "VerifyAbsent");
        var misorderedCleanup = lifecycle.Events
            .SetItem(parentAbsent.Order - 1, childAbsent with { Order = parentAbsent.Order })
            .SetItem(childAbsent.Order - 1, parentAbsent with { Order = childAbsent.Order });
        var badCleanup = tracer.FromRuntime("fixture", original with { Lifecycle = lifecycle with { Events = misorderedCleanup } });
        Assert.That(badCleanup.Complete, Is.False);
        Assert.That(badCleanup.Diagnostics.Select(item => item.Code), Does.Contain("FT_CLEANUP_ORDER"));
    }

    [TestCase("normal", ReproductionOutcome.ReproducedAuthorizedBehavior)]
    [TestCase("unchanged-write", ReproductionOutcome.DifferentBehavior)]
    [TestCase("unavailable-write", ReproductionOutcome.Incomplete)]
    [TestCase("creation-failure", ReproductionOutcome.ExecutionFailed)]
    public async Task Reproduction_UsesFreshBindingsAndComparesSemanticEvidence(string mode, ReproductionOutcome expected)
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        var handler = new ReproductionHandler(mode);
        using var client = factory.CreateDefaultClient(handler);
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().AddUnifiedDetectionAnalysis().BuildServiceProvider();
        var credentials = new Credentials(false);
        var sessions = new LocalHttpRelatedResourceSessions(client, credentials);
        var runner = new RunMultiIdentityReadSequence(provider.GetRequiredService<ValidateOpenApiWorkflow>(),
            new RelatedResourceSequenceExecutor(sessions, sessions), new AuthorizationOracle(),
            new HttpScenarioRequestExecutor(client, credentials, new()), new JsonReadEvidenceVerifier(),
            provider.GetRequiredService<RunUnifiedDetectionAnalysis>());
        var tracer = new TraceFindingEvidence();
        var reproduce = new ReproduceAuthorizedSequence(runner, tracer);
        var sequence = await LoadRuntimeSequence();
        var original = await Run(runner, sequence);
        Assert.That(original.Outcome, Is.EqualTo(OpenApiLifecycleReadOutcome.Verified));
        var trace = tracer.FromRuntime("fixture", original);
        Assert.That(trace.Complete, Is.True, string.Join(", ", trace.Diagnostics.Select(item => item.Code)));
        Assert.That(trace.Steps.Any(step => step.IsFinding), Is.False);
        Assert.That(trace.Steps.Where(step => step.Step.Mode == IdentityReadMode.PolicyOnly).Select(step => step.OccurrenceId), Is.All.Null);
        Assert.That(reproduce.Prepare("fixture", "cross-organization-policy", original).Rejection, Is.EqualTo(ReproductionOutcome.Unsupported));
        Assert.That(reproduce.Prepare("fixture", "unknown", original).Rejection, Is.EqualTo(ReproductionOutcome.InvalidInput));
        var corrupt = original with { Lifecycle = original.Lifecycle! with { ExecutionId = Guid.NewGuid() } };
        Assert.That(reproduce.Prepare("fixture", "alice-owner-read", corrupt).Rejection, Is.EqualTo(ReproductionOutcome.InvalidInput));
        var steps = original.Steps;
        var missing = original with { Steps = steps.SetItem(0, steps[0] with { RuntimeEvidence = null }) };
        Assert.That(reproduce.Prepare("fixture", "alice-owner-read", missing).Rejection, Is.EqualTo(ReproductionOutcome.Incomplete));
        var definition = reproduce.Prepare("fixture", "alice-owner-read", original).Definition!;
        Assert.That(definition.RequiredSteps[3].Step.DependsOn, Is.EqualTo(sequence.Steps[3].DependsOn));
        Assert.That(definition.RequiredSteps.Select(step => step.Step.IntendedValue), Is.All.Null);
        var calls = handler.Requests;
        var invalid = await reproduce.ExecuteAsync(Fixture("absent-spec.yaml"), Fixture("multi-identity-read-mapping.json"), definition);
        Assert.That(invalid.Outcome, Is.EqualTo(ReproductionOutcome.InvalidInput));
        Assert.That(handler.Requests, Is.EqualTo(calls));

        handler.Fresh = true;
        var result = await reproduce.ExecuteAsync(Fixture("openapi-lifecycle-read.yaml"), Fixture("multi-identity-read-mapping.json"), definition);

        Assert.That(result.Outcome, Is.EqualTo(expected), string.Join(", ", result.Diagnostics.Select(item => item.Code)));
        if (mode == "creation-failure")
        {
            Assert.That(result.Cleanup!.Failure, Is.EqualTo("CreateUnconfirmed"));
            Assert.That(result.Fresh, Is.Null);
            return;
        }
        Assert.That(result.Fresh!.ExecutionId, Is.Not.EqualTo(trace.ExecutionId));
        Assert.That(result.Fresh.Bindings.Select(binding => binding.Identity.Id)
            .Intersect(trace.Bindings.Select(binding => binding.Identity.Id)), Is.Empty);
        Assert.That(result.Fresh.Steps.Select(step => step.LogicalId), Is.EqualTo(trace.Steps.Select(step => step.LogicalId)));
        Assert.That(result.Fresh.Steps[0].OccurrenceId, Is.Not.EqualTo(trace.Steps[0].OccurrenceId));
        Assert.That(original.Steps, Is.EqualTo(steps));
        Assert.That(result.Original!.Bindings, Is.EqualTo(original.Bindings));
        Assert.That(result.Cleanup!.HasUnresolvedCleanup, Is.False);
        foreach (var binding in trace.Bindings.Concat(result.Fresh.Bindings))
        {
            using var observer = DocumentCrudTests.CreateClient(factory, binding.Owner);
            var attachment = binding.Identity.Type == RelatedResourceType.Attachment ? "/attachments" : "";
            using var response = await observer.GetAsync($"/documents{attachment}/{binding.Identity.Id:N}");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }

    private sealed class ReproductionHandler(string mode) : DelegatingHandler
    {
        private bool afterWrite;
        public bool Fresh { get; set; }
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (Fresh && mode == "creation-failure" && request.Method == HttpMethod.Post)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            if (Fresh && request.RequestUri!.AbsolutePath.StartsWith("/documents/attachments/", StringComparison.Ordinal))
            {
                if (request.Method == HttpMethod.Put)
                {
                    afterWrite = true;
                    if (mode == "unchanged-write")
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
                }
                else if (request.Method == HttpMethod.Get && afterWrite && mode == "unavailable-write")
                {
                    afterWrite = false;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                }
            }
            return base.SendAsync(request, cancellationToken);
        }
    }
}
