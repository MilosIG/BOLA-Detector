using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using BolaTestApi;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public class OpenApiOwnerReadIntegrationTests
{
    private const string OperationKey = "GET /documents/{documentId}";

    [Test]
    public async Task Observe_UsesMappedOperationForOneRealOwnerRead()
    {
        await using var factory = new WebApplicationFactory<TestApiProgram>();
        var services = Services();
        services.AddSingleton<ITestCredentialProvider, FixtureCredentials>();
        var recorder = new RequestRecorder(factory.Server.CreateHandler());
        services.AddHttpClient<IScenarioRequestExecutor, HttpScenarioRequestExecutor>()
            .ConfigurePrimaryHttpMessageHandler(() => recorder);
        using var provider = services.BuildServiceProvider();

        var result = await Run(provider);

        Assert.That(result.Outcome, Is.EqualTo(OpenApiOwnerReadOutcome.Verified), result.Diagnostics.LastOrDefault()?.Message);
        Assert.That(recorder.Requests, Is.EqualTo(new[] { ("GET", "/secure/documents/doc-1", "alice") }));
        Assert.That(result.Trace!.PolicyCase, Is.EqualTo(result.Workflow.Plan!.Cases.Single(item => item.Id == result.Trace.PolicyCase.Id)));
        Assert.That(result.Trace.Identifier.ParameterName, Is.EqualTo("documentId"));
        Assert.That(result.Trace.OperationId, Is.EqualTo("secureRead"));
        Assert.That(result.BaselineVerified, Is.True);
        Assert.That(result.ResourceIdentityVerified, Is.True);
        Assert.That(result.ReadEvidence!.Actual.ProtectedFields, Is.EqualTo(ReadEvidenceCompleteness.Complete));
        Assert.That(result.ReadEvidence.Fields.Single().Comparison, Is.EqualTo(ReadFieldComparison.Equal));
        Assert.That(result.Verdict, Is.EqualTo(FindingVerdict.NoViolationObserved));
    }

    [TestCase("invalid")]
    [TestCase("mapping")]
    [TestCase("unsupported")]
    [TestCase("denied")]
    [TestCase("correspondence")]
    public async Task Observe_RejectedInputNeverReachesTransport(string reason)
    {
        var services = Services();
        var transport = new StubTransport(new(null, 0, "Timeout"), null);
        services.AddSingleton<IScenarioRequestExecutor>(transport);
        using var provider = services.BuildServiceProvider();
        var path = reason == "invalid" ? Fixture("absent.yaml") : Fixture("openapi-owner-read.yaml");
        using var directory = new TemporaryDirectory();
        if (reason == "correspondence")
        {
            path = Path.Combine(directory.Path, "changed.yaml");
            await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(Fixture("openapi-owner-read.yaml")))
                .Replace("operationId: secureRead", "operationId: otherRead", StringComparison.Ordinal));
        }

        var result = await Run(provider, path, reason == "unsupported" ? "HEAD /documents/{documentId}" : OperationKey,
            reason == "denied" ? AuthorizationContext.SameOrganizationNonOwner : AuthorizationContext.Owner,
            reason == "mapping" ? Fixture("absent.json") : null);

        Assert.That(result.Outcome, Is.EqualTo(OpenApiOwnerReadOutcome.Rejected));
        Assert.That(result.Diagnostics, Is.Not.Empty);
        Assert.That(result.Observation, Is.Null);
        Assert.That(transport.Calls, Is.Zero);
    }

    [TestCase(null, "Timeout", OpenApiOwnerReadOutcome.ObservationFailed)]
    [TestCase(200, null, OpenApiOwnerReadOutcome.EvidenceIncomplete)]
    public async Task Observe_DistinguishesTransportFailureAndIncompleteEvidence(int? status, string? error, OpenApiOwnerReadOutcome expected)
    {
        var services = Services();
        var transport = new StubTransport(new(status, 2, error), "{}");
        services.AddSingleton<IScenarioRequestExecutor>(transport);
        using var provider = services.BuildServiceProvider();

        var result = await Run(provider);

        Assert.That(result.Outcome, Is.EqualTo(expected));
        Assert.That(result.Trace, Is.Not.Null);
        Assert.That(result.BaselineVerified, Is.False);
        Assert.That(result.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
        Assert.That(transport.Calls, Is.EqualTo(1));
    }

    [Test]
    public async Task Observe_ReportsVerifiedIdentityWhenProtectedEvidenceIsMissing()
    {
        var services = Services();
        services.AddSingleton<IScenarioRequestExecutor>(new StubTransport(new(200, 14, null), """{"id":"doc-1"}"""));
        using var provider = services.BuildServiceProvider();

        var result = await Run(provider);

        Assert.That(result.Outcome, Is.EqualTo(OpenApiOwnerReadOutcome.EvidenceIncomplete));
        Assert.That(result.HttpSucceeded, Is.True);
        Assert.That(result.ResourceIdentityVerified, Is.True);
        Assert.That(result.ProtectedEvidenceAvailable, Is.False);
        Assert.That(result.ReadEvidence!.Fields.Single().Actual, Is.EqualTo(ReadFieldPresence.Missing));
        Assert.That(result.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
    }

    private static IServiceCollection Services() => new ServiceCollection().AddBolaDetection().AddOpenApiWorkflowValidation()
        .AddTransient<ObserveOpenApiOwnerRead>();

    private static Task<OpenApiOwnerReadResult> Run(IServiceProvider provider, string? path = null,
        string operation = OperationKey, AuthorizationContext context = AuthorizationContext.Owner, string? mapping = null) =>
        provider.GetRequiredService<ObserveOpenApiOwnerRead>().ExecuteAsync(path ?? Fixture("openapi-owner-read.yaml"),
            mapping ?? Fixture("openapi-owner-read-mapping.json"), operation, context);

    private static string Fixture(string file)
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        return Path.Combine(directory!.FullName, "configs", file);
    }

    private sealed class FixtureCredentials : ITestCredentialProvider
    {
        public string Resolve(TestIdentity identity) => identity.CredentialReference == "env:ALICE_TEST_USER"
            ? "alice" : throw new InvalidOperationException();
    }

    private sealed class RequestRecorder(HttpMessageHandler handler) : DelegatingHandler(handler)
    {
        public List<(string Method, string Path, string Identity)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method.Method, request.RequestUri!.AbsolutePath, request.Headers.GetValues("X-Test-User").Single()));
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class StubTransport(ResponseObservation observation, string? body) : IScenarioRequestExecutor
    {
        public int Calls { get; private set; }

        public Task<ObservedResponse> ExecuteAsync(ApiOperation operation, TestResource resource, TestIdentity identity,
            ValidatedDetectionConfiguration configuration, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ObservedResponse("/fixture", observation, body));
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("bola-owner-read-");
        public string Path => directory.FullName;

        public void Dispose()
        {
            File.Delete(System.IO.Path.Combine(Path, "changed.yaml"));
            directory.Delete();
        }
    }
}
