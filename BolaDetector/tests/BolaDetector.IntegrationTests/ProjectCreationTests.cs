using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed class ProjectCreationTests
{
    private const string Projects = "/api/projects";
    private const string Owner = "opaque-platform-owner";
    private const string NoDatabase = "Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1";
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.Zero).AddTicks(1234567);

    [Test]
    public async Task CookieAndAntiforgeryCreateAnOwnedActiveProjectWithoutChangingTheLegacyList()
    {
        var persistence = new FixtureProjects();
        await using var factory = CreateFactory(persistence);
        using var browser = CreateBrowser(factory, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        browser.DefaultRequestHeaders.Add("X-Test-User", "other");
        browser.DefaultRequestHeaders.Add("X-User-Id", "other");
        using var response = await browser.PostAsJsonAsync(Projects + "?ownerId=other", new { name = "  Café API  " });
        var project = await CheckCreatedAsync(response, "Café API");
        Assert.That(project.CreatedAt, Is.EqualTo(Now.UtcDateTime.AddTicks(-7)));
        Assert.That(persistence.Rows.Single(), Is.EqualTo((Owner, project.Id, "Café API", project.CreatedAt)));

        using var details = await browser.GetAsync(response.Headers.Location);
        Assert.That(details.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(details.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(await details.Content.ReadAsStringAsync(), Is.EqualTo(await response.Content.ReadAsStringAsync()));
        using var other = CreateBrowser(factory, "another-owner");
        using var inaccessible = await other.GetAsync(response.Headers.Location);
        await CheckProblemAsync(inaccessible, 404, "project_not_found");

        using var list = await browser.GetAsync(Projects);
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var row = json.RootElement.EnumerateArray().Single();
        Assert.That(row.EnumerateObject().Select(field => field.Name), Is.EquivalentTo(new[] { "id", "name", "baseUrl", "openApiDocument" }));
        Assert.That(row.GetProperty("id").GetGuid(), Is.EqualTo(project.Id));
        Assert.That(row.GetProperty("baseUrl").GetString(), Is.Empty);
        Assert.That(row.GetProperty("openApiDocument").GetString(), Is.Empty);
    }

    [Test]
    public async Task AnonymousInvalidIdentityAndHttpRequestsAreChallengedBeforePersistence()
    {
        var persistence = new FixtureProjects();
        await using var factory = CreateFactory(persistence);
        using var anonymous = CreateBrowser(factory);
        using var invalid = CreateBrowser(factory, " ");
        using var insecure = CreateBrowser(factory, Owner, "http");
        foreach (var browser in new[] { anonymous, invalid, insecure })
        {
            using var response = await browser.PostAsJsonAsync(Projects, new { name = "Fixture" });
            await CheckProblemAsync(response, 401, "authentication_required");
        }

        Assert.That(persistence.Calls, Is.Zero);
    }

    [Test]
    public async Task MissingAndInvalidAntiforgeryTokensNeverCreateProjects()
    {
        var persistence = new FixtureProjects();
        await using var factory = CreateFactory(persistence);
        using var browser = CreateBrowser(factory, Owner);
        using var missing = await browser.PostAsJsonAsync(Projects, new { name = "Fixture" });
        await CheckProblemAsync(missing, 400, "invalid_antiforgery");
        await SessionTests.RefreshAntiforgeryAsync(browser);
        browser.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", "invalid-fixture-token");
        using var invalid = await browser.PostAsJsonAsync(Projects, new { name = "Fixture" });
        await CheckProblemAsync(invalid, 400, "invalid_antiforgery");
        Assert.That(persistence.Calls, Is.Zero);
    }

    [TestCase("{\"name\":null}")]
    [TestCase("{\"name\":\"   \"}")]
    [TestCase("{}")]
    [TestCase("[\"Fixture\"]")]
    [TestCase("{")]
    [TestCase("{\"name\":\"Fixture\",\"name\":\"Duplicate\"}")]
    [TestCase("{\"name\":\"Fixture\",\"ownerId\":\"other\"}")]
    [TestCase("{\"id\":\"client\",\"name\":\"Fixture\"}")]
    [TestCase("{\"name\":\"Fixture\",\"createdAt\":null,\"archivedAt\":null}")]
    [TestCase("{\"name\":\"\\uD800\"}")]
    public async Task InvalidOrOverpostedJsonNeverReachesPersistence(string body)
    {
        var persistence = new FixtureProjects();
        await using var factory = CreateFactory(persistence);
        using var browser = CreateBrowser(factory, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var response = await browser.PostAsync(Projects, new StringContent(body, Encoding.UTF8, "application/json"));
        await CheckProblemAsync(response, 400, "invalid_request");
        Assert.That(persistence.Calls, Is.Zero);
    }

    [Test]
    public async Task BodyLimitsAndContentTypeAreEnforcedBeforePersistence()
    {
        var persistence = new FixtureProjects();
        await using var factory = CreateFactory(persistence);
        using var browser = CreateBrowser(factory, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var missing = await browser.PostAsync(Projects, null);
        await CheckProblemAsync(missing, 400, "invalid_request");
        using var unsupported = await browser.PostAsync(Projects, new StringContent("Fixture"));
        await CheckProblemAsync(unsupported, 415, "unsupported_media_type");
        using var oversized = await browser.PostAsync(Projects, new StringContent(new string('x', 4097), Encoding.UTF8, "application/json"));
        await CheckProblemAsync(oversized, 413, "body_too_large");
        using var streamed = await browser.PostAsync(Projects, new UnknownLengthJson());
        await CheckProblemAsync(streamed, 413, "body_too_large");
        Assert.That(persistence.Calls, Is.Zero);
    }

    [TestCase(401, "authentication_required")]
    [TestCase(503, "platform_unavailable")]
    [TestCase(500, "internal_error")]
    public async Task OwnerDeletionAndStoreFailuresReturnSafeErrors(int status, string code)
    {
        var persistence = new FixtureProjects
        {
            Failure = status switch
            {
                401 => new UnauthorizedAccessException("synthetic diagnostic"),
                503 => new DbUpdateException("synthetic diagnostic"),
                _ => new InvalidOperationException("synthetic diagnostic")
            }
        };
        await using var factory = CreateFactory(persistence);
        using var browser = CreateBrowser(factory, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var response = await browser.PostAsJsonAsync(Projects, new { name = "Fixture" });
        await CheckProblemAsync(response, status, code);
        Assert.That(persistence.Calls, Is.EqualTo(1));
        Assert.That(persistence.Rows, Is.Empty);
    }

    internal static async Task<(Guid Id, DateTime CreatedAt)> CheckCreatedAsync(HttpResponseMessage response, string name)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var project = json.RootElement;
        Assert.That(project.EnumerateObject().Select(field => field.Name), Is.EquivalentTo(new[] { "id", "name", "createdAt", "archivedAt" }));
        Assert.That(project.GetProperty("name").GetString(), Is.EqualTo(name));
        Assert.That(project.GetProperty("archivedAt").ValueKind, Is.EqualTo(JsonValueKind.Null));
        var id = project.GetProperty("id").GetGuid();
        Assert.That(response.Headers.Location?.OriginalString, Is.EqualTo($"/api/projects/{id:D}"));
        var createdAt = project.GetProperty("createdAt").GetDateTime();
        Assert.That(id, Is.Not.EqualTo(Guid.Empty));
        Assert.That(createdAt.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(createdAt.Ticks % TimeSpan.TicksPerMicrosecond, Is.Zero);
        return (id, createdAt);
    }

    private static async Task CheckProblemAsync(HttpResponseMessage response, int status, string code)
    {
        Assert.That((int)response.StatusCode, Is.EqualTo(status));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(response.Headers.Location, Is.Null);
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        Assert.That(json.RootElement.GetProperty("code").GetString(), Is.EqualTo(code));
        Assert.That(body, Does.Not.Contain("synthetic diagnostic"));
    }

    private static WebApplicationFactory<Program> CreateFactory(FixtureProjects persistence) =>
        RegistrationTests.CreatePlatformFactory(NoDatabase, configure: services =>
        {
            services.Configure<IdentityOptions>(options => options.ClaimsIdentity.UserIdClaimType = CurrentUserTests.IdClaim);
            services.RemoveAll<IProjectPersistence>();
            services.RemoveAll<IApiProjectReader>();
            services.RemoveAll<IManagedProjectReader>();
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<IProjectPersistence>(persistence);
            services.AddSingleton<IApiProjectReader>(persistence);
            services.AddSingleton<IManagedProjectReader>(persistence);
            services.AddSingleton<TimeProvider, FixedClock>();
        });

    private static HttpClient CreateBrowser(WebApplicationFactory<Program> factory, string? owner = null, string scheme = "https")
    {
        var browser = factory.CreateClient(new() { BaseAddress = new Uri($"{scheme}://localhost"), AllowAutoRedirect = false });
        if (owner is not null)
        {
            browser.DefaultRequestHeaders.Add("Cookie", CurrentUserTests.Ticket(factory, owner));
        }

        return browser;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class UnknownLengthJson : HttpContent
    {
        public UnknownLengthJson() => Headers.ContentType = new("application/json");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(new string('x', 4097))).AsTask();
    }

    private sealed class FixtureProjects : IProjectPersistence, IApiProjectReader, IManagedProjectReader
    {
        internal List<(string Owner, Guid Id, string Name, DateTime CreatedAt)> Rows { get; } = [];
        internal int Calls { get; private set; }
        internal Exception? Failure { get; init; }

        public Task CreateAsync(string trustedOwnerId, Guid projectId, string name, DateTime createdAt, CancellationToken cancellationToken)
        {
            Calls++;
            if (Failure is { } failure)
            {
                return Task.FromException(failure);
            }

            Rows.Add((trustedOwnerId, projectId, name, createdAt));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ApiProject>> ReadAsync(string trustedOwnerId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ApiProject>>(Rows.Where(row => row.Owner == trustedOwnerId)
                .Select(row => new ApiProject { Id = row.Id, Name = row.Name }).ToArray());

        public Task<ProjectDetails?> FindDetailsAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.Where(row => row.Owner == trustedOwnerId && row.Id == projectId)
                .Select(row => new ProjectDetails(row.Id, row.Name, row.CreatedAt, null)).SingleOrDefault());

        public Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string trustedOwnerId, ProjectPageQuery query,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task AppendVersionsAsync(string trustedOwnerId, Guid projectId, PreparedProjectVersions versions,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
