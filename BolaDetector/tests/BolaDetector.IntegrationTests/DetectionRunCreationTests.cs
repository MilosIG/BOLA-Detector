using System.Net;
using System.Text;
using System.Text.Json;
using BolaDetector.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed class DetectionRunCreationTests
{
    private const string Owner = "run-fixture-owner";
    private const string Payload = """{"configurationVersion":2}""";
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Sibling = Guid.NewGuid();
    private static readonly string Route = RunPath(Project);

    [Test]
    public async Task SubmissionReturnsOnlyMetadataAndDoesNotDeduplicateOrExposeDetails()
    {
        var store = new Store();
        await using var app = Factory(store);
        using var browser = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        for (var i = 0; i < 2; i++)
        {
            using var created = await SendAsync(browser, Route, Payload);
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(created.Headers.CacheControl?.NoStore, Is.True);
            using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            var body = json.RootElement;
            var id = body.GetProperty("runId").GetGuid();
            Assert.That(created.Headers.Location?.OriginalString, Is.EqualTo($"{Route}/{id:D}"));
            Assert.That(body.EnumerateObject().Count(), Is.EqualTo(10));
            Assert.That(body.GetProperty("projectId").GetGuid(), Is.EqualTo(Project));
            Assert.That(body.GetProperty("configurationVersion").GetUInt32(), Is.EqualTo(2));
            Assert.That(body.GetProperty("authorizationModelVersion").GetUInt32(), Is.EqualTo(1));
            Assert.That(body.GetProperty("openApiSpecificationVersion").GetUInt32(), Is.EqualTo(4));
            Assert.That(body.GetProperty("kind").GetString(), Is.EqualTo("managed"));
            Assert.That(body.GetProperty("status").GetString(), Is.EqualTo("submitted"));
            Assert.That(body.GetProperty("createdAt").GetDateTime().Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(body.GetProperty("startedAt").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(body.GetProperty("finishedAt").ValueKind, Is.EqualTo(JsonValueKind.Null));
            using var reserved = await browser.GetAsync(created.Headers.Location);
            Assert.That(reserved.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
        Assert.That(store.Runs.Select(run => run.RunId), Is.Unique);
        Assert.That(store.Runs, Has.Count.EqualTo(2));
    }

    [TestCase("")]
    [TestCase("{")]
    [TestCase("[]")]
    [TestCase("{}")]
    [TestCase("{\"configurationVersion\":null}")]
    [TestCase("{\"configurationVersion\":\"2\"}")]
    [TestCase("{\"configurationVersion\":1.5}")]
    [TestCase("{\"configurationVersion\":0}")]
    [TestCase("{\"configurationVersion\":-1}")]
    [TestCase("{\"configurationVersion\":4294967296}")]
    [TestCase("{\"configurationVersion\":2,\"configurationVersion\":2}")]
    [TestCase("{\"configurationVersion\":2,\"runId\":\"client\"}")]
    [TestCase("{\"configurationVersion\":2,\"ownerUserId\":\"client\"}")]
    [TestCase("{\"configurationVersion\":2,\"status\":\"running\"}")]
    public async Task InvalidInputsNeverReachPersistence(string payload)
    {
        var store = new Store();
        await using var app = Factory(store);
        using var browser = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var bad = await SendAsync(browser, Route, payload);
        await ProjectReadTests.AssertProblemAsync(bad, 400, "invalid_request");
        Assert.That(store.Calls, Is.Zero);
    }

    [Test]
    public async Task SecurityPreflightConcealsProjectsAndRejectsUntrustedRequests()
    {
        var store = new Store();
        await using var app = Factory(store);
        using var anonymous = Browser(app);
        using var invalid = Browser(app);
        invalid.DefaultRequestHeaders.Add("Cookie", "__Host-Bola.Session=invalid");
        using var other = Browser(app, "another-owner");
        using var owner = Browser(app, Owner);
        using var noIdentity = await SendAsync(anonymous, Route, Payload);
        using var invalidIdentity = await SendAsync(invalid, Route, Payload);
        await ProjectReadTests.AssertProblemAsync(noIdentity, 401, "authentication_required");
        await ProjectReadTests.AssertProblemAsync(invalidIdentity, 401, "authentication_required");
        using var csrf = await SendAsync(owner, Route, Payload);
        await ProjectReadTests.AssertProblemAsync(csrf, 400, "invalid_antiforgery");
        await SessionTests.RefreshAntiforgeryAsync(owner);
        await SessionTests.RefreshAntiforgeryAsync(other);
        using var unencrypted = await SendAsync(owner, "http://localhost" + Route, Payload);
        Assert.That(unencrypted.IsSuccessStatusCode, Is.False);
        using var forbidden = await SendAsync(other, Route, Payload);
        using var missing = await SendAsync(owner, RunPath(Guid.NewGuid()), Payload);
        using var malformed = await SendAsync(owner, "/api/projects/malformed/detection-runs", Payload);
        foreach (var rejected in new[] { forbidden, missing, malformed })
            await ProjectReadTests.AssertProblemAsync(rejected, 404, "project_not_found");
        Assert.That(store.Calls, Is.Zero);
    }

    [Test]
    public async Task ArchiveAndExactVersionContractsAreEnforced()
    {
        var store = new Store { Archived = true };
        await using var app = Factory(store);
        using var owner = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(owner);
        using var blocked = await SendAsync(owner, Route, Payload);
        await ProjectReadTests.AssertProblemAsync(blocked, 409, "project_archived");
        Assert.That(store.Calls, Is.Zero);
        store.Archived = false;
        using var foreign = await SendAsync(owner, RunPath(Sibling), Payload);
        using var absent = await SendAsync(owner, Route, """{"configurationVersion":1}""");
        foreach (var rejected in new[] { foreign, absent })
            await ProjectReadTests.AssertProblemAsync(rejected, 422, "invalid_version_reference");
        Assert.That(store.Runs, Is.Empty);
        using var restored = await SendAsync(owner, Route, Payload);
        Assert.That(restored.StatusCode, Is.EqualTo(HttpStatusCode.Created));
    }

    [Test]
    public async Task TransportLimitsAndProviderFailureUseSanitizedProblems()
    {
        var store = new Store { Fail = true };
        await using var app = Factory(store);
        using var owner = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(owner);
        using var absent = await owner.PostAsync(Route, null);
        await ProjectReadTests.AssertProblemAsync(absent, 400, "invalid_request");
        using var large = await SendAsync(owner, Route, Payload + new string(' ', 4096));
        using var wrongMedia = await SendAsync(owner, Route, Payload, "text/plain");
        await ProjectReadTests.AssertProblemAsync(large, 413, "body_too_large");
        Assert.That(await large.Content.ReadAsStringAsync(), Does.Contain("4 KiB"));
        await ProjectReadTests.AssertProblemAsync(wrongMedia, 415, "unsupported_media_type");
        using var stream = new UnknownLengthBody();
        using var streamed = await owner.PostAsync(Route, stream);
        await ProjectReadTests.AssertProblemAsync(streamed, 413, "body_too_large");
        Assert.That(store.Calls, Is.Zero);
        using var failure = await SendAsync(owner, Route, Payload);
        await ProjectReadTests.AssertProblemAsync(failure, 503, "platform_unavailable");
        Assert.That(await failure.Content.ReadAsStringAsync(), Does.Not.Contain("fixture provider detail"));
        Assert.That(store.Runs, Is.Empty);
    }

    private static string RunPath(Guid project) => $"/api/projects/{project:D}/detection-runs";

    private static async Task<HttpResponseMessage> SendAsync(HttpClient browser, string path, string json, string type = "application/json")
    {
        using var content = new StringContent(json, Encoding.UTF8, type);
        return await browser.PostAsync(path, content);
    }

    private static WebApplicationFactory<Program> Factory(Store store) =>
        RegistrationTests.CreatePlatformFactory("Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1",
            configure: services =>
            {
                services.Configure<IdentityOptions>(options => options.ClaimsIdentity.UserIdClaimType = CurrentUserTests.IdClaim);
                services.RemoveAll<IManagedProjectReader>();
                services.RemoveAll<IDetectionRunSubmissionStore>();
                services.AddSingleton<IManagedProjectReader>(store);
                services.AddSingleton<IDetectionRunSubmissionStore>(store);
                services.AddTransient<IDetectionEngine>(_ => throw new InvalidOperationException("Submission must not resolve an engine."));
            });

    private static HttpClient Browser(WebApplicationFactory<Program> app, string? owner = null)
    {
        var browser = app.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        if (owner is not null)
            browser.DefaultRequestHeaders.Add("Cookie", CurrentUserTests.Ticket(app, owner));
        return browser;
    }

    private sealed class UnknownLengthBody : HttpContent
    {
        internal UnknownLengthBody() => Headers.ContentType = new("application/json");

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(Payload + new string(' ', 4096))).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class Store : IManagedProjectReader, IDetectionRunSubmissionStore
    {
        internal bool Archived { get; set; }
        internal bool Fail { get; init; }
        internal int Calls { get; private set; }
        internal List<SubmittedDetectionRun> Runs { get; } = [];

        public Task<ProjectDetails?> FindDetailsAsync(string owner, Guid project, CancellationToken token) =>
            Task.FromResult(owner == Owner && (project == Project || project == Sibling)
                ? new ProjectDetails(project, "Fixture", DateTime.UnixEpoch, Archived ? DateTime.UnixEpoch : null) : null);

        public Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string owner, ProjectPageQuery query, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<DetectionRunSubmissionResult> SubmitAsync(string owner, Guid project, uint version, Guid id, DateTime created,
            CancellationToken token)
        {
            Assert.That(owner, Is.EqualTo(Owner));
            Calls++;
            if (Fail)
                return Task.FromException<DetectionRunSubmissionResult>(new DbUpdateException("fixture provider detail"));
            if (project != Project || version != 2)
                return Task.FromResult(new DetectionRunSubmissionResult(DetectionRunSubmissionStatus.ConfigurationMissing));

            var run = new SubmittedDetectionRun(project, id, "managed", "submitted", version, 1, 4, created, null, null);
            Runs.Add(run);
            return Task.FromResult(new DetectionRunSubmissionResult(DetectionRunSubmissionStatus.Created, run));
        }
    }
}
