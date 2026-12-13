using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BolaDetector.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed partial class DetectionRunCreationTests
{
    private const string Owner = "run-fixture-owner";
    private const string Payload = """{"configurationVersion":2}""";
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Sibling = Guid.NewGuid();
    private static readonly string Route = RunPath(Project);

    [Test]
    public async Task SubmissionReturnsOnlyMetadataAndDoesNotDeduplicate()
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
            using var detail = await browser.GetAsync(created.Headers.Location);
            Assert.That(detail.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(detail.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(await detail.Content.ReadAsStringAsync(), Is.EqualTo(await created.Content.ReadAsStringAsync()));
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

    [Test]
    public async Task ManagedReadsPageByTiedUuidAndPreserveExactMetadataOnArchivedProjects()
    {
        var store = new Store { Archived = true };
        var first = new SubmittedDetectionRun(Project, Guid.Parse("a0000000-0000-0000-0000-000000000002"),
            "managed", "completed", 2, 1, 4, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch.AddSeconds(1));
        var second = first with { RunId = Guid.Parse("10000000-0000-0000-0000-000000000001") };
        var history = first with { RunId = Guid.NewGuid(), Kind = "historical" };
        var analysis = history with { RunId = Guid.NewGuid(), Kind = "analysis" };
        store.Runs.AddRange([second, history, analysis, first]);
        await using var app = Factory(store);
        using var browser = Browser(app, Owner);
        using var foreign = Browser(app, "another-owner");
        using var anonymous = Browser(app);
        using var response = await browser.GetAsync(Route + "?limit=1&status=completed&configurationVersion=2");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var row = json.RootElement.GetProperty("items")[0];
        Assert.That(row.GetProperty("runId").GetGuid(), Is.EqualTo(first.RunId));
        Assert.That(row.GetProperty("configurationVersion").GetUInt32(), Is.EqualTo(2));
        Assert.That(row.GetProperty("authorizationModelVersion").GetUInt32(), Is.EqualTo(1));
        Assert.That(row.GetProperty("openApiSpecificationVersion").GetUInt32(), Is.EqualTo(4));
        Assert.That(row.GetProperty("finishedAt").GetDateTime().Kind, Is.EqualTo(DateTimeKind.Utc));
        using var archivedDetail = await browser.GetAsync(Route + $"/{first.RunId}");
        Assert.That(archivedDetail.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(archivedDetail.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(await archivedDetail.Content.ReadAsStringAsync(), Is.EqualTo(row.GetRawText()));
        var cursor = json.RootElement.GetProperty("nextCursor").GetString();
        using var next = await browser.GetFromJsonAsync<JsonDocument>(Route + $"?limit=2&status=completed&configurationVersion=2&cursor={cursor}");
        Assert.That(next!.RootElement.GetProperty("items")[0].GetProperty("runId").GetGuid(), Is.EqualTo(second.RunId));
        Assert.That(next.RootElement.GetProperty("nextCursor").ValueKind, Is.EqualTo(JsonValueKind.Null));
        using var empty = await browser.GetFromJsonAsync<JsonDocument>(RunPath(Sibling));
        Assert.That(empty!.RootElement.GetProperty("items").GetArrayLength(), Is.Zero);
        foreach (var path in new[] { Route + $"/{history.RunId}", Route + $"/{analysis.RunId}", Route + "/bad",
                     Route + $"/{Guid.NewGuid()}", RunPath(Sibling) + $"/{first.RunId}" })
        {
            using var rejected = await browser.GetAsync(path);
            await ProjectReadTests.AssertProblemAsync(rejected, 404, "run_not_found");
        }
        foreach (var path in new[] { Route + $"?cursor={cursor}", RunPath(Sibling) + $"?status=completed&configurationVersion=2&cursor={cursor}" })
        {
            using var rejected = await browser.GetAsync(path);
            await ProjectReadTests.AssertProblemAsync(rejected, 400, "invalid_request");
        }
        using var inaccessible = await foreign.GetAsync(Route + $"/{first.RunId}");
        await ProjectReadTests.AssertProblemAsync(inaccessible, 404, "project_not_found");
        using var missing = await browser.GetAsync(RunPath(Guid.NewGuid()));
        await ProjectReadTests.AssertProblemAsync(missing, 404, "project_not_found");
        using var unauthenticated = await anonymous.GetAsync(Route);
        await ProjectReadTests.AssertProblemAsync(unauthenticated, 401, "authentication_required");
        using var insecure = await browser.GetAsync("http://localhost" + Route);
        Assert.That(insecure.IsSuccessStatusCode, Is.False);
    }

    [TestCase("?limit=0")]
    [TestCase("?limit=101")]
    [TestCase("?limit=1&LIMIT=2")]
    [TestCase("?status=unknown")]
    [TestCase("?status=")]
    [TestCase("?limit=2147483648")]
    [TestCase("?configurationVersion=0")]
    [TestCase("?status=Running")]
    [TestCase("?configurationVersion=4294967296")]
    [TestCase("?cursor=invalid")]
    [TestCase("?sort=createdAt")]
    public async Task RunListingRejectsInvalidParameters(string query)
    {
        await using var app = Factory(new());
        using var browser = Browser(app, Owner);
        using var rejected = await browser.GetAsync(Route + query);
        await ProjectReadTests.AssertProblemAsync(rejected, 400, "invalid_request");
    }

    [Test]
    public async Task RunListing_WhenLoggingProviderFails_PreservesSanitizedPersistenceError()
    {
        using var provider = new UnavailableLogProvider();
        await using var factory = Factory(new() { FailReads = true });
        await using var app = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddLogging(logging => logging.AddProvider(provider))));
        using var browser = Browser(app, Owner);

        using var failed = await browser.GetAsync(Route);

        Assert.That(provider.Attempted, Is.True);
        await ProjectReadTests.AssertProblemAsync(failed, 503, "platform_unavailable");
        Assert.That(await failed.Content.ReadAsStringAsync(), Does.Not.Contain("fixture provider detail"));
    }

    private sealed class UnavailableLogProvider : ILoggerProvider, ILogger
    {
        public bool Attempted { get; private set; }
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Error;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Dispose() { }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            Attempted = true;
            throw new UnauthorizedAccessException("Synthetic log provider denied access.");
        }
    }

    [Test]
    public async Task RunListingSanitizesProviderFailures()
    {
        await using var app = Factory(new() { FailReads = true });
        using var browser = Browser(app, Owner);
        using var failed = await browser.GetAsync(Route);
        await ProjectReadTests.AssertProblemAsync(failed, 503, "platform_unavailable");
        Assert.That(await failed.Content.ReadAsStringAsync(), Does.Not.Contain("fixture provider detail"));
    }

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
                services.RemoveAll<IProjectAccessReader>();
                services.RemoveAll<IDetectionRunReader>();
                services.RemoveAll<IDetectionRunSubmissionStore>();
                services.AddSingleton<IManagedProjectReader>(store);
                services.AddSingleton<IProjectAccessReader>(store);
                services.AddSingleton<IDetectionRunReader>(store);
                services.AddSingleton<IDetectionRunSubmissionStore>(store);
                services.AddSingleton<IOwnedRunCancellationStore>(store);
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

    private sealed partial class Store : IManagedProjectReader, IProjectAccessReader, IDetectionRunSubmissionStore, IDetectionRunReader
    {
        internal bool Archived { get; set; }
        internal bool Fail { get; init; }
        internal bool FailReads { get; init; }
        internal int Calls { get; private set; }
        internal List<SubmittedDetectionRun> Runs { get; } = [];

        public Task<ProjectDetails?> FindDetailsAsync(string owner, Guid project, CancellationToken token) =>
            Task.FromResult(owner == Owner && (project == Project || project == Sibling)
                ? new ProjectDetails(project, "Fixture", DateTime.UnixEpoch, Archived ? DateTime.UnixEpoch : null) : null);

        public Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string owner, ProjectPageQuery query, CancellationToken token) =>
            throw new NotSupportedException();

        public async Task<ProjectAccessMetadata?> FindOwnedAsync(string owner, Guid project, CancellationToken token) =>
            await FindDetailsAsync(owner, project, token) is { } details ? new(project, details.ArchivedAt is not null) : null;

        public Task<IReadOnlyList<SubmittedDetectionRun>> ListAsync(string owner, Guid project, DetectionRunQuery query, CancellationToken token)
        {
            if (FailReads)
                throw new DbUpdateException("fixture provider detail");
            var rows = Visible(owner, project)
                .Where(row => (query.Status is null || row.Status == query.Status) &&
                    (query.ConfigurationVersion is null || row.ConfigurationVersion == query.ConfigurationVersion))
                .Where(row => query.After is not { } after || row.CreatedAt < after.CreatedAt ||
                    (row.CreatedAt == after.CreatedAt && row.RunId.CompareTo(after.RunId) < 0))
                .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.RunId).Take(query.Limit + 1).ToArray();
            return Task.FromResult<IReadOnlyList<SubmittedDetectionRun>>(rows);
        }

        public Task<SubmittedDetectionRun?> FindAsync(string owner, Guid project, Guid run, CancellationToken token) =>
            Task.FromResult(Visible(owner, project).SingleOrDefault(row => row.RunId == run));

        private IEnumerable<SubmittedDetectionRun> Visible(string owner, Guid project) => Runs.Where(row =>
            owner == Owner && row.ProjectId == project && row.Kind == "managed");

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
