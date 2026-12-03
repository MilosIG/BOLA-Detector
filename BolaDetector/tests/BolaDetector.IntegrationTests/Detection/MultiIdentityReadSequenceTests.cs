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
    [TestCase("read-failure", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("cancel", OpenApiLifecycleReadOutcome.Cancelled)]
    [TestCase("recover", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("cleanup", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("bad-credential", OpenApiLifecycleReadOutcome.Incomplete)]
    [TestCase("bad-binding", OpenApiLifecycleReadOutcome.Incomplete)]
    public async Task Execute_AttributesTransportAndCleanupToAssignedOwners(string mode, OpenApiLifecycleReadOutcome expected)
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var cancellation = new CancellationTokenSource();
        var calls = new List<Call>();
        using var lifecycleClient = factory.CreateDefaultClient(new Recorder(calls, false, mode, cancellation));
        using var readClient = factory.CreateDefaultClient(new Recorder(calls, true, mode, cancellation));
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().BuildServiceProvider();
        var workflow = provider.GetRequiredService<ValidateOpenApiWorkflow>();
        var credentials = new Credentials(mode == "bad-credential");
        var sessions = new LocalHttpRelatedResourceSessions(lifecycleClient, credentials);
        var oracle = new SpyOracle();
        IOwnerRelatedResourceSequenceExecutor executor = new RelatedResourceSequenceExecutor(sessions, sessions);
        if (mode == "bad-binding")
            executor = new WrongOwnerObservation(executor);
        var useCase = new RunMultiIdentityReadSequence(workflow, executor,
            oracle, new HttpScenarioRequestExecutor(readClient, credentials, new()), new JsonReadEvidenceVerifier());
        var sequence = await LoadSequence();

        var result = await Run(useCase, sequence, cancellation.Token);

        Assert.That(result.Outcome, Is.EqualTo(expected), string.Join(", ", result.Diagnostics.Select(item => item.Code)));
        if (mode == "bad-credential")
        {
            Assert.That(calls, Is.Empty);
            Assert.That(result.Steps.Select(step => step.Outcome), Is.All.EqualTo(IdentityReadOutcome.NotExecuted));
            return;
        }

        var history = result.Lifecycle!;
        var alice = history.Resources[0].Identity!.Id;
        var attachment = history.Resources[1].Identity!.Id;
        var bob = history.Resources[2].Identity!.Id;
        var reads = calls.Where(call => call.Method == "Read").ToArray();
        if (mode == "recover")
        {
            Assert.That(history.Resources[2].Recovered, Is.True);
            Assert.That(calls.Any(call => call is { Method: "GET", Owner: "bob" } &&
                call.Path.StartsWith("/documents/creations/", StringComparison.Ordinal)), Is.True);
            Assert.That(reads, Is.Empty);
        }
        else if (mode == "bad-binding")
        {
            Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("MS_BINDING"));
            Assert.That(result.Bindings, Is.Empty);
            Assert.That(reads, Is.Empty);
        }
        else
        {
            Assert.That(result.Bindings.Select(binding => binding.ExecutionId), Is.All.EqualTo(history.ExecutionId));
            Assert.That(result.Bindings[1].Parent, Is.EqualTo(result.Bindings[0].Identity));
            Assert.That(result.Bindings.Select(binding => binding.Organization), Is.All.EqualTo("org-a"));
            Assert.That(reads[0], Is.EqualTo(new Call("Read", $"/documents/{alice:N}", "alice")));
        }

        if (mode is "verified" or "cleanup")
        {
            Assert.That(reads, Is.EqualTo(new[] { new Call("Read", $"/documents/{alice:N}", "alice"),
                new Call("Read", $"/documents/{bob:N}", "bob") }));
            Assert.That(result.Steps.Select(step => step.Outcome), Is.EqualTo(new[] { IdentityReadOutcome.Verified,
                IdentityReadOutcome.Verified, IdentityReadOutcome.PolicyEvaluated, IdentityReadOutcome.PolicyEvaluated }));
            Assert.That(result.Steps.Select(step => step.ExpectedAllowed), Is.EqualTo(new[] { true, true, false, false }));
            Assert.That(result.Steps.Take(2).Select(step => step.Evidence!.ProtectedDataMatched), Is.All.True);
            Assert.That(result.Steps.Skip(2).Select(step => step.Observation), Is.All.Null);
            Assert.That(result.Steps[2].Binding!.Selection.Case.Context, Is.EqualTo(AuthorizationContext.SameOrganizationNonOwner));
            Assert.That(result.Steps[3].Binding!.Selection.Case.Context, Is.EqualTo(AuthorizationContext.CrossOrganization));
            Assert.That(result.Steps[3].Actor!.OrganizationId, Is.Not.EqualTo(result.Steps[0].Actor!.OrganizationId));
            Assert.That(oracle.Actors, Is.EqualTo(result.Steps.Select(step => step.Actor!.Id)));
        }
        if (mode == "read-failure")
        {
            Assert.That(reads, Has.Length.EqualTo(1));
            Assert.That(result.Steps.Select(step => step.Outcome), Is.EqualTo(new[] { IdentityReadOutcome.Failed,
                IdentityReadOutcome.Blocked, IdentityReadOutcome.Blocked, IdentityReadOutcome.Blocked }));
        }
        if (mode == "cancel")
            Assert.That(result.Steps[0].Outcome, Is.EqualTo(IdentityReadOutcome.Cancelled));

        var deletes = calls.Where(call => call.Method == "DELETE").ToArray();
        Assert.That(deletes.Take(2), Is.EqualTo(new[] { new Call("DELETE", $"/documents/{bob:N}", "bob"),
            new Call("DELETE", $"/documents/attachments/{attachment:N}", "alice") }));
        Assert.That(reads.All(read => calls.IndexOf(read) < calls.IndexOf(deletes[0])), Is.True);
        Assert.That(calls.Any(call => call.Owner == "carol"), Is.False);
        Assert.That(history.HasUnresolvedCleanup, Is.EqualTo(mode == "cleanup"));
        if (mode == "cleanup")
        {
            Assert.That(deletes, Has.Length.EqualTo(2));
            Assert.That(history.Events.Any(item => item.Resource == "alice-document" && item.Outcome == "BlockedByDependent"), Is.True);
            return;
        }
        Assert.That(deletes.Last(), Is.EqualTo(new Call("DELETE", $"/documents/{alice:N}", "alice")));
        foreach (var deleted in deletes)
        {
            using var observer = DocumentCrudTests.CreateClient(factory, deleted.Owner);
            using var response = await observer.GetAsync(deleted.Path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }

    [TestCase("actor")]
    [TestCase("duplicate-step")]
    [TestCase("forward-dependency")]
    [TestCase("cross-owner-read")]
    [TestCase("cross-owner-parent")]
    [TestCase("duplicate-identity")]
    public async Task Execute_RejectsInvalidSequenceBeforeOpeningLifecycle(string fault)
    {
        var sequence = await LoadSequence();
        var first = sequence.Steps[0];
        sequence = fault switch
        {
            "actor" => sequence with { Steps = [first with { Actor = "unknown" }] },
            "duplicate-step" => sequence with { Steps = [first, first] },
            "forward-dependency" => sequence with { Steps = [first with { DependsOn = [sequence.Steps[1].Id] }, sequence.Steps[1]] },
            "cross-owner-read" => sequence with { Steps = [first with { Actor = "bob" }] },
            "cross-owner-parent" => sequence with { Resources = sequence.Resources.SetItem(1, sequence.Resources[1] with { Owner = "bob" }) },
            _ => sequence
        };
        var services = new ServiceCollection().AddOpenApiWorkflowValidation();
        if (fault == "duplicate-identity")
            services.AddSingleton<IOpenApiMappingLoader, AmbiguousMappingLoader>();
        using var provider = services.BuildServiceProvider();
        var lifecycle = new NeverOpen();
        var useCase = new RunMultiIdentityReadSequence(provider.GetRequiredService<ValidateOpenApiWorkflow>(), lifecycle,
            new AuthorizationOracle(), null!, new JsonReadEvidenceVerifier());

        var result = await Run(useCase, sequence);

        Assert.That(result.Outcome, Is.EqualTo(OpenApiLifecycleReadOutcome.Invalid));
        Assert.That(result.Lifecycle, Is.Null);
        Assert.That(lifecycle.Calls, Is.Zero);
    }

    private static Task<MultiIdentityReadSequence> LoadSequence() =>
        new JsonMultiIdentityReadSequenceLoader().LoadAsync(Fixture("multi-identity-read-sequence.json"), CancellationToken.None);

    private static Task<MultiIdentityReadResult> Run(RunMultiIdentityReadSequence workflow, MultiIdentityReadSequence sequence,
        CancellationToken token = default) =>
        workflow.ExecuteAsync(Fixture("openapi-lifecycle-read.yaml"), Fixture("multi-identity-read-mapping.json"), sequence, token);

    private static string Fixture(string file)
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        return Path.Combine(directory!.FullName, "configs", file);
    }

    private sealed record Call(string Method, string Path, string Owner);

    private sealed class Recorder(List<Call> calls, bool detectionRead, string mode, CancellationTokenSource cancellation)
        : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var owner = request.Headers.GetValues("X-Test-User").Single();
            calls.Add(new(detectionRead ? "Read" : request.Method.Method, request.RequestUri!.AbsolutePath, owner));
            if (detectionRead && mode == "cancel")
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            }
            if ((detectionRead && mode == "read-failure") ||
                (mode == "cleanup" && request.Method == HttpMethod.Delete && owner == "bob"))
                return new(HttpStatusCode.ServiceUnavailable);

            var response = await base.SendAsync(request, token);
            if (mode == "recover" && request.Method == HttpMethod.Post && owner == "bob")
            {
                response.Dispose();
                throw new HttpRequestException("Simulated lost creation acknowledgement.");
            }

            return response;
        }
    }

    private sealed class Credentials(bool swapBob) : ITestCredentialProvider
    {
        public string Resolve(TestIdentity identity) => identity.CredentialReference switch
        {
            "env:ALICE_TEST_USER" => "alice",
            "env:BOB_TEST_USER" => swapBob ? "alice" : "bob",
            _ => throw new InvalidOperationException("Unexpected identity dispatch.")
        };
    }

    private sealed class SpyOracle : IAuthorizationOracle
    {
        private readonly AuthorizationOracle inner = new();
        public List<Guid> Actors { get; } = [];

        public bool IsAllowed(TestIdentity identity, TestResource resource, AccessRule rule)
        {
            Actors.Add(identity.Id);
            return inner.IsAllowed(identity, resource, rule);
        }
    }

    private sealed class NeverOpen : IOwnerRelatedResourceSequenceExecutor
    {
        public int Calls { get; private set; }

        public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence,
            ImmutableDictionary<string, ConfiguredIdentity> owners, ValidatedDetectionConfiguration configuration,
            Func<RelatedResourceResult, CancellationToken, Task> observeBeforeCleanup, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("Unexpected lifecycle execution.");
        }
    }

    private sealed class WrongOwnerObservation(IOwnerRelatedResourceSequenceExecutor inner) : IOwnerRelatedResourceSequenceExecutor
    {
        public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence,
            ImmutableDictionary<string, ConfiguredIdentity> owners, ValidatedDetectionConfiguration configuration,
            Func<RelatedResourceResult, CancellationToken, Task> observeBeforeCleanup, CancellationToken cancellationToken) =>
            inner.ExecuteAsync(sequence, owners, configuration, (live, token) =>
            {
                var tracked = live.Resources[2];
                var snapshot = tracked.LastConfirmedState!;
                var observation = snapshot.Observation with { State = snapshot.Observation.State! with { Owner = "alice" } };
                snapshot = snapshot with { Observation = observation };
                return observeBeforeCleanup(live with
                {
                    Resources = live.Resources.SetItem(2, tracked with { LastConfirmedState = snapshot, Observations = [snapshot] })
                }, token);
            }, cancellationToken);
    }

    private sealed class AmbiguousMappingLoader : IOpenApiMappingLoader
    {
        public async Task<(OpenApiMappingConfiguration Mapping, ValidatedDetectionConfiguration Model)> LoadAsync(string path,
            CancellationToken cancellationToken)
        {
            var (mapping, model) = await new JsonOpenApiMappingLoader().LoadAsync(path, cancellationToken);
            return (mapping, ValidatedDetectionConfiguration.Create(new DetectionConfiguration
            {
                TargetOrigin = model.TargetOrigin,
                TimeoutSeconds = model.TimeoutSeconds,
                Identities = [.. model.Identities.Select(identity => identity.Name == "bob" ? identity with { Name = "alice" } : identity)],
                Operations = [.. model.Operations],
                Resources = [.. model.Resources],
                Rules = [.. model.Rules],
                ProtectedProperties = [.. model.ProtectedProperties]
            }));
        }
    }
}
