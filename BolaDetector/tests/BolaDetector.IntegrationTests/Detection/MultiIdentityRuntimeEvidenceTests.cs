using System.Collections.Immutable;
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
    [TestCase("verified", OpenApiLifecycleReadOutcome.Verified)]
    [TestCase("unchanged", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("still-present", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("unavailable", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("missing-baseline", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("unacknowledged", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("cancel-write", OpenApiLifecycleReadOutcome.Cancelled)]
    [TestCase("unresolved-cleanup", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("wrong-execution", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("wrong-order", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("wrong-resource", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("wrong-owner", OpenApiLifecycleReadOutcome.Incomplete)]
    public async Task RuntimeEvidence_UsesIndependentOperationWindows(string fault, OpenApiLifecycleReadOutcome expected)
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var cancellation = new CancellationTokenSource();
        var handler = new MutationHandler(fault, cancellation);
        using var client = factory.CreateDefaultClient(handler);
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().AddUnifiedDetectionAnalysis().BuildServiceProvider();
        var credentials = new Credentials(false);
        var sessions = new LocalHttpRelatedResourceSessions(client, credentials);
        IOwnerRuntimeResourceSequenceExecutor executor = new RelatedResourceSequenceExecutor(sessions, sessions);
        if (fault.StartsWith("wrong-", StringComparison.Ordinal))
            executor = new ChangedWindow(executor, fault);

        var sequence = await LoadRuntimeSequence();
        var useCase = new RunMultiIdentityReadSequence(provider.GetRequiredService<ValidateOpenApiWorkflow>(), executor,
            new AuthorizationOracle(), new HttpScenarioRequestExecutor(client, credentials, new()), new JsonReadEvidenceVerifier(),
            provider.GetRequiredService<RunUnifiedDetectionAnalysis>());

        var result = await Run(useCase, sequence, cancellation.Token);

        Assert.That(result.Outcome, Is.EqualTo(expected), string.Join(",", result.Steps.Select(step => step.Diagnostic)));
        Assert.That(result.Lifecycle!.HasUnresolvedCleanup, Is.EqualTo(fault == "unresolved-cleanup"));
        Assert.That(result.Steps.Take(2).Select(step => step.RuntimeEvidence!.Assessment.Read!.ReadEvidence!.Actual.ResourceIdentityVerified),
            Is.All.True);
        Assert.That(result.Steps.Skip(4).Select(step => step.RuntimeEvidence), Is.All.Null);
        Assert.That(result.Steps.Skip(4).Select(step => step.Observation), Is.All.Null);
        Assert.That(result.Steps[2].Step.IntendedValue, Is.Null);
        var write = result.Steps[2].RuntimeEvidence?.Assessment.Write;
        var delete = result.Steps[3].RuntimeEvidence?.Assessment.Delete;
        switch (fault)
        {
            case "verified":
                Assert.That(write!.StateEvidence, Is.EqualTo(RecordedWriteEvidence.IntendedChange));
                Assert.That(delete!.ResultingState, Is.EqualTo(DeleteResultingState.VerifiedAbsent));
                Assert.That(delete.BaselineVerified, Is.True);
                Assert.That(result.RuntimeAnalysis!.Total, Is.EqualTo(4));
                Assert.That(result.RuntimeAnalysis.Assessments.Select(item => item.Operation), Is.EqualTo(new[]
                    { AssessmentOperation.Read, AssessmentOperation.Read, AssessmentOperation.Write, AssessmentOperation.Delete }));
                Assert.That(result.RuntimeAnalysis.Assessments.Select(item => item.ExecutionId), Is.All.EqualTo(result.Lifecycle.ExecutionId));
                var attachment = result.Bindings.Single(item => item.Identity.Type == RelatedResourceType.Attachment);
                Assert.That(result.Steps[2].RuntimeEvidence!.Resource, Is.EqualTo(attachment));
                Assert.That(write.Scope.ParentId, Is.EqualTo(attachment.Parent!.Id.ToString("N")));
                foreach (var step in result.Steps.Skip(2).Take(2))
                {
                    var order = step.RuntimeEvidence!.MutationOrders!;
                    Assert.That(order.Before < order.Operation && order.Operation < order.After, Is.True);
                    Assert.That(result.Lifecycle.Events[order.After - 1].Operation,
                        Is.EqualTo(step.Step.Operation == AssessmentOperation.Write ? "Observe" : "VerifyAbsent"));
                }
                Assert.That(result.Lifecycle.Events.Any(item => item.Resource == attachment.LogicalResourceId &&
                    item.Operation == "CleanupDelete"), Is.False);
                Assert.That(handler.AttachmentDeletes, Is.EqualTo(1));
                break;
            case "unchanged":
                Assert.That(write!.StateEvidence, Is.EqualTo(RecordedWriteEvidence.Unchanged));
                Assert.That(result.Steps[3].Outcome, Is.EqualTo(IdentityReadOutcome.Blocked));
                break;
            case "still-present":
                Assert.That(delete!.ResultingState, Is.EqualTo(DeleteResultingState.Present));
                Assert.That(delete.Finding.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
                Assert.That(result.Lifecycle.Events.Any(item => item.Resource == "alice-attachment" && item.Operation == "CleanupDelete"), Is.True);
                Assert.That(handler.AttachmentDeletes, Is.EqualTo(2));
                break;
            case "unavailable":
                Assert.That(write!.Issue, Is.EqualTo(WriteEvidenceIssue.UnusableState));
                Assert.That(result.Steps[3].Outcome, Is.EqualTo(IdentityReadOutcome.Blocked));
                break;
            case "missing-baseline":
                Assert.That(result.Steps[2].Diagnostic, Is.EqualTo("MutationBaselineUnverified"));
                Assert.That(handler.AttachmentWrites, Is.Zero);
                break;
            case "unacknowledged":
                Assert.That(write!.Issue, Is.EqualTo(WriteEvidenceIssue.AttributionUncertain));
                Assert.That(result.Steps[3].Outcome, Is.EqualTo(IdentityReadOutcome.Blocked));
                break;
            case "cancel-write":
                Assert.That(result.Steps[2].Outcome, Is.EqualTo(IdentityReadOutcome.Cancelled));
                Assert.That(result.Steps[3].Outcome, Is.EqualTo(IdentityReadOutcome.NotExecuted));
                Assert.That(result.Lifecycle.Events.Any(item => item.Resource == "alice-attachment" && item.Operation == "CleanupDelete"), Is.True);
                break;
            case "unresolved-cleanup":
                Assert.That(write!.Issue, Is.EqualTo(WriteEvidenceIssue.None));
                Assert.That(delete!.ResultingState, Is.EqualTo(DeleteResultingState.VerifiedAbsent));
                Assert.That(result.Diagnostics.Select(item => item.Code), Does.Contain("MS_CLEANUP"));
                break;
            default:
                Assert.That(result.Steps[2].Diagnostic, Is.EqualTo("MutationWindowMismatch"));
                Assert.That(write, Is.Null);
                Assert.That(result.Steps[3].Outcome, Is.EqualTo(IdentityReadOutcome.Blocked));
                break;
        }
    }

    [TestCase("operation-key")]
    [TestCase("dependency")]
    [TestCase("wrong-actor")]
    [TestCase("write-after-delete")]
    public async Task RuntimeEvidence_RejectsUnsupportedMutationDefinitions(string fault)
    {
        var sequence = await LoadRuntimeSequence();
        var write = sequence.Steps[2];
        var delete = sequence.Steps[3];
        sequence = fault switch
        {
            "operation-key" => sequence with { Steps = sequence.Steps.SetItem(2, write with { OperationKey = "PUT /arbitrary/{id}" }) },
            "dependency" => sequence with { Steps = sequence.Steps.SetItem(3, delete with { DependsOn = [] }) },
            "wrong-actor" => sequence with { Steps = sequence.Steps.SetItem(2, write with { Actor = "bob" }) },
            _ => sequence with { Steps = [.. sequence.Steps, write with { Id = "repeat-write", DependsOn = [delete.Id] }] }
        };
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().AddUnifiedDetectionAnalysis().BuildServiceProvider();
        var unopened = new NeverOpen();
        var runtime = new ChangedWindow(unopened, "");
        var useCase = new RunMultiIdentityReadSequence(provider.GetRequiredService<ValidateOpenApiWorkflow>(), runtime,
            new AuthorizationOracle(), null!, new JsonReadEvidenceVerifier(), provider.GetRequiredService<RunUnifiedDetectionAnalysis>());

        var result = await Run(useCase, sequence);

        Assert.That(result.Outcome, Is.EqualTo(OpenApiLifecycleReadOutcome.Invalid));
        Assert.That(runtime.RuntimeCalls, Is.Zero);
        Assert.That(unopened.Calls, Is.Zero);
    }

    private static Task<MultiIdentityReadSequence> LoadRuntimeSequence() =>
        new JsonMultiIdentityReadSequenceLoader().LoadAsync(Fixture("runtime-evidence-sequence.json"), CancellationToken.None);

    private sealed class MutationHandler(string fault, CancellationTokenSource cancellation) : DelegatingHandler
    {
        private int attachmentReads;
        public int AttachmentWrites { get; private set; }
        public int AttachmentDeletes { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var attachment = request.RequestUri!.AbsolutePath.StartsWith("/documents/attachments/", StringComparison.Ordinal);
            if (!attachment)
            {
                if (fault == "unresolved-cleanup" && request.Method == HttpMethod.Delete)
                    return new(HttpStatusCode.ServiceUnavailable);
                return await base.SendAsync(request, token);
            }

            if (request.Method == HttpMethod.Get)
            {
                attachmentReads++;
                if ((fault == "missing-baseline" && attachmentReads == 2) ||
                    (fault == "unavailable" && attachmentReads == 3))
                    return new(HttpStatusCode.ServiceUnavailable);
            }
            if (request.Method == HttpMethod.Put)
            {
                AttachmentWrites++;
                if (fault == "unchanged")
                    return new(HttpStatusCode.NoContent);
                if (fault == "cancel-write")
                {
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                }
            }
            if (request.Method == HttpMethod.Delete)
            {
                AttachmentDeletes++;
                if (fault == "still-present" && AttachmentDeletes == 1)
                    return new(HttpStatusCode.NoContent);
            }

            var response = await base.SendAsync(request, token);
            if (fault == "unacknowledged" && request.Method == HttpMethod.Put)
            {
                response.Dispose();
                return new(HttpStatusCode.ServiceUnavailable);
            }
            return response;
        }
    }

    private sealed class ChangedWindow(IOwnerRelatedResourceSequenceExecutor inner, string fault) : IOwnerRuntimeResourceSequenceExecutor
    {
        public int RuntimeCalls { get; private set; }

        public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence,
            ImmutableDictionary<string, ConfiguredIdentity> owners, ValidatedDetectionConfiguration configuration,
            Func<RelatedResourceResult, CancellationToken, Task> observeBeforeCleanup, CancellationToken cancellationToken) =>
            inner.ExecuteAsync(sequence, owners, configuration, observeBeforeCleanup, cancellationToken);

        public Task<RelatedResourceResult> ExecuteRuntimeAsync(RelatedResourceSequence sequence,
            ImmutableDictionary<string, ConfiguredIdentity> owners, ValidatedDetectionConfiguration configuration,
            Func<RelatedResourceResult, Func<LiveAttachmentMutation, Task<LiveMutationWindow>>, CancellationToken, Task> observeBeforeCleanup,
            CancellationToken cancellationToken)
        {
            RuntimeCalls++;
            return ((IOwnerRuntimeResourceSequenceExecutor)inner).ExecuteRuntimeAsync(sequence, owners, configuration,
                (live, mutate, token) => observeBeforeCleanup(live, async mutation =>
                {
                    var window = await mutate(mutation);
                    return fault switch
                    {
                        "wrong-execution" => window with { Lifecycle = window.Lifecycle with { ExecutionId = Guid.NewGuid() } },
                        "wrong-order" => window with { OperationOrder = window.OperationOrder - 1 },
                        "wrong-owner" => window with { Lifecycle = window.Lifecycle with { Owner = "bob" } },
                        _ => window with
                        {
                            Lifecycle = window.Lifecycle with
                            {
                                Resources = [.. window.Lifecycle.Resources
                            .Where(item => item.Definition.Id != mutation.Binding.LogicalResourceId)]
                            }
                        }
                    };
                }, token), cancellationToken);
        }
    }
}
