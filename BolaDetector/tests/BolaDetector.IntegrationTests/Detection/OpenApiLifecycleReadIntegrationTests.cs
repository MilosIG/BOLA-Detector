using System.Collections.Concurrent;
using System.Net;
using System.Text;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public class OpenApiLifecycleReadIntegrationTests
{
    [TestCase("verified", OpenApiLifecycleReadOutcome.Verified)]
    [TestCase("identity", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("title", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("timeout", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("denied", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("cancel", OpenApiLifecycleReadOutcome.Cancelled)]
    [TestCase("cleanup", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("unbound", OpenApiLifecycleReadOutcome.Incomplete)]
    public async Task Observe_UsesLiveGeneratedBindingsAndPreservesCleanup(string mode, OpenApiLifecycleReadOutcome outcome)
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var cancellation = new CancellationTokenSource();
        var events = new ConcurrentQueue<(string Method, string Path)>();
        using var lifecycleClient = factory.CreateDefaultClient(new RecordingHandler(events, mode, lifecycle: true, cancellation));
        using var readClient = factory.CreateDefaultClient(new RecordingHandler(events, mode, lifecycle: false, cancellation));
        using var observer = DocumentCrudTests.CreateClient(factory, "alice");
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().BuildServiceProvider();
        var oracle = new RuntimeOracle(mode != "denied");
        ILiveRelatedResourceSequenceExecutor executor = new RelatedResourceSequenceExecutor(new LocalHttpRelatedResourceSessions(lifecycleClient));
        if (mode == "unbound")
            executor = new MissingBinding(executor);
        var workflow = new ObserveOpenApiLifecycleRead(provider.GetRequiredService<ValidateOpenApiWorkflow>(), executor,
            oracle, new HttpScenarioRequestExecutor(readClient, new FixtureCredentials(), new()), new JsonReadEvidenceVerifier());

        var result = await Run(workflow, token: cancellation.Token);

        Assert.That(result.Outcome, Is.EqualTo(outcome), string.Join(", ", result.Diagnostics.Select(item => item.Code)));
        var lifecycle = result.Lifecycle!;
        Assert.That(lifecycle.HasUnresolvedCleanup, Is.EqualTo(mode == "cleanup"));
        var document = lifecycle.Resources[0].Identity!.Id.ToString("N");
        var attachment = lifecycle.Resources[1].Identity!.Id.ToString("N");
        var documentPath = "/documents/" + document;
        var attachmentPath = "/documents/attachments/" + attachment;
        var calls = events.ToArray();
        if (mode != "unbound")
        {
            Assert.That(result.ReadBinding!.Resource.Id, Is.EqualTo(document));
            Assert.That(result.Resources.All(item => item.ExecutionId == lifecycle.ExecutionId), Is.True);
            Assert.That(result.Resources[1].Parent, Is.EqualTo(result.Resources[0].Identity));
            Assert.That(oracle.Resources.Single(), Is.EqualTo(result.ReadBinding.Resource));
        }

        if (mode is "denied" or "unbound")
            Assert.That(calls.Any(call => call.Method == "Read"), Is.False);
        else
            Assert.That(Array.IndexOf(calls, ("Read", documentPath)), Is.InRange(1, Array.IndexOf(calls, ("DELETE", attachmentPath)) - 1));

        if (mode == "identity")
            Assert.That(result.Evidence!.Details!.Actual.ResourceIdentityVerified, Is.False);
        if (mode == "title")
            Assert.That(result.Evidence!.Details!.Fields.Single().Comparison, Is.EqualTo(ReadFieldComparison.Different));
        if (outcome == OpenApiLifecycleReadOutcome.Verified)
            Assert.That(result.Evidence!.Details!.Fields.Single().Comparison, Is.EqualTo(ReadFieldComparison.Equal));
        if (mode == "cleanup")
        {
            Assert.That(lifecycle.Events.Any(item => item.Outcome == "BlockedByDependent"), Is.True);
            return;
        }

        Assert.That(calls.Where(call => call.Method == "DELETE").Select(call => call.Path),
            Is.EqualTo(new[] { attachmentPath, documentPath }));
        using var absentDocument = await observer.GetAsync(documentPath);
        using var absentAttachment = await observer.GetAsync(attachmentPath);
        Assert.That(absentDocument.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(absentAttachment.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Observe_WhenExecutionsOverlap_KeepsRuntimeBindingsAndPolicySnapshotSeparate()
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var client = factory.CreateClient();
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().BuildServiceProvider();
        var executor = new RelatedResourceSequenceExecutor(new LocalHttpRelatedResourceSessions(client));
        var oracle = new RuntimeOracle(true);
        var requests = new SnapshotTrackingRequests(new HttpScenarioRequestExecutor(client, new FixtureCredentials(), new()));
        var workflow = new ObserveOpenApiLifecycleRead(provider.GetRequiredService<ValidateOpenApiWorkflow>(), executor,
            oracle, requests, new JsonReadEvidenceVerifier());

        var rejected = await Run(workflow, "GET /documents/{unsupported}");
        Assert.That(rejected.Outcome, Is.EqualTo(OpenApiLifecycleReadOutcome.Invalid));
        Assert.That(rejected.Lifecycle, Is.Null);
        Assert.That(requests.Models, Is.Empty);
        var results = await Task.WhenAll(Run(workflow), Run(workflow));

        Assert.That(results.Select(item => item.Outcome), Is.All.EqualTo(OpenApiLifecycleReadOutcome.Verified));
        Assert.That(results.Select(item => item.Lifecycle!.ExecutionId).Distinct().Count(), Is.EqualTo(2));
        Assert.That(results.SelectMany(item => item.Resources).Select(item => item.Identity).Distinct().Count(), Is.EqualTo(4));
        Assert.That(requests.Models.Distinct().Count(), Is.EqualTo(2));
        foreach (var model in requests.Models)
            Assert.That(model.Resources.Select(resource => resource.Id), Is.EqualTo(new[] { "doc-1", "doc-2" }));
    }

    private static Task<OpenApiLifecycleReadResult> Run(ObserveOpenApiLifecycleRead workflow,
        string key = "GET /documents/{documentId}", CancellationToken token = default)
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        return workflow.ExecuteAsync(Path.Combine(configs, "openapi-lifecycle-read.yaml"),
            Path.Combine(configs, "openapi-lifecycle-read-mapping.json"), key, token);
    }

    private sealed class FixtureCredentials : ITestCredentialProvider
    {
        public string Resolve(TestIdentity identity) => identity.CredentialReference == "env:ALICE_TEST_USER"
            ? "alice" : throw new InvalidOperationException();
    }

    private sealed class RuntimeOracle(bool allow) : IAuthorizationOracle
    {
        private readonly AuthorizationOracle oracle = new();
        public ConcurrentQueue<TestResource> Resources { get; } = new();

        public bool IsAllowed(TestIdentity identity, TestResource resource, AccessRule rule)
        {
            Resources.Enqueue(resource);
            return allow && oracle.IsAllowed(identity, resource, rule);
        }
    }

    private sealed class RecordingHandler(ConcurrentQueue<(string, string)> events, string mode, bool lifecycle,
        CancellationTokenSource cancellation) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            events.Enqueue((lifecycle ? request.Method.Method : "Read", path));
            if (lifecycle && mode == "cleanup" && request.Method == HttpMethod.Delete)
                return new(HttpStatusCode.ServiceUnavailable);
            if (!lifecycle && mode == "timeout")
                throw new HttpRequestException();
            if (!lifecycle && mode == "cancel")
            {
                cancellation.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (!lifecycle && mode is "identity" or "title")
            {
                var body = mode == "identity" ? """{"id":"different","title":"17"}""" :
                    System.Text.Json.JsonSerializer.Serialize(new { id = path.Split('/')[^1], title = "different" });
                response.Content.Dispose();
                response.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }
            return response;
        }
    }

    private sealed class SnapshotTrackingRequests(IScenarioRequestExecutor inner) : IScenarioRequestExecutor
    {
        public ConcurrentQueue<ValidatedDetectionConfiguration> Models { get; } = new();

        public Task<ObservedResponse> ExecuteAsync(ApiOperation operation, TestResource resource, TestIdentity identity,
            ValidatedDetectionConfiguration configuration, CancellationToken cancellationToken)
        {
            Models.Enqueue(configuration);
            return inner.ExecuteAsync(operation, resource, identity, configuration, cancellationToken);
        }
    }

    private sealed class MissingBinding(ILiveRelatedResourceSequenceExecutor inner) : ILiveRelatedResourceSequenceExecutor
    {
        public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence, CancellationToken cancellationToken) =>
            inner.ExecuteAsync(sequence, cancellationToken);

        public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence,
            Func<RelatedResourceResult, CancellationToken, Task> observeBeforeCleanup, CancellationToken cancellationToken) =>
            inner.ExecuteAsync(sequence, (result, token) =>
                observeBeforeCleanup(result with { Resources = [.. result.Resources.Skip(1)] }, token), cancellationToken);
    }
}
