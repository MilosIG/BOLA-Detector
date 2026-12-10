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
public sealed class ProjectMutationTests
{
    private const string Owner = "opaque-mutation-owner";
    private const string NoDatabase = "Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1";
    private static readonly DateTime Timestamp = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc).AddTicks(1234560);
    private static readonly Guid Id = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly string Path = $"/api/projects/{Id:D}";

    [Test]
    public async Task OwnerCanRenameArchiveAndRestoreWithCompatibleReads()
    {
        var store = new Store();
        await using var app = CreateFactory(store);
        using var browser = CreateBrowser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var renamed = await browser.PatchAsJsonAsync(Path, new { name = "  Café  " });
        await CheckDetailsAsync(renamed, "Café", null);
        using var repeatedName = await browser.PatchAsJsonAsync(Path, new { name = "Café" });
        await CheckDetailsAsync(repeatedName, "Café", null);
        using var archive = await browser.PostAsync(Path + "/archive", null);
        await CheckDetailsAsync(archive, "Café", Timestamp.AddMinutes(1));
        using var repeatedArchive = await browser.PostAsync(Path + "/archive", null);
        await CheckDetailsAsync(repeatedArchive, "Café", Timestamp.AddMinutes(1));
        using var archivedRename = await browser.PatchAsJsonAsync(Path, new { name = "blocked" });
        await ProjectReadTests.AssertProblemAsync(archivedRename, 409, "project_archived");
        using var details = await browser.GetAsync(Path);
        await CheckDetailsAsync(details, "Café", Timestamp.AddMinutes(1));
        const string managed = "/api/projects?view=managed";
        Assert.That((await ProjectReadTests.ReadPageAsync(browser, managed)).Ids, Is.EqualTo(new[] { Id }));
        Assert.That((await ProjectReadTests.ReadPageAsync(browser, managed + "&state=active")).Ids, Is.Empty);
        Assert.That((await ProjectReadTests.ReadPageAsync(browser, managed + "&state=archived")).Ids, Is.EqualTo(new[] { Id }));
        using var restore = await browser.PostAsync(Path + "/restore", null);
        await CheckDetailsAsync(restore, "Café", null);
        using var repeatedRestore = await browser.PostAsync(Path + "/restore", null);
        await CheckDetailsAsync(repeatedRestore, "Café", null);
        Assert.That((await ProjectReadTests.ReadPageAsync(browser, managed + "&state=active")).Ids, Is.EqualTo(new[] { Id }));
        Assert.That((await ProjectReadTests.ReadPageAsync(browser, managed + "&state=archived")).Ids, Is.Empty);
        using var legacy = await browser.GetAsync("/api/projects");
        using var json = JsonDocument.Parse(await legacy.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.EnumerateArray().Single().GetProperty("name").GetString(), Is.EqualTo("Café"));
    }

    [TestCase("{\"name\":\" \"}")]
    [TestCase("{\"name\":\"new\",\"name\":\"second\"}")]
    [TestCase("{\"name\":\"new\",\"ownerId\":\"another-owner\"}")]
    [TestCase("{")]
    public async Task InvalidRenameNeverReachesPersistence(string body)
    {
        var store = new Store();
        await using var app = CreateFactory(store);
        using var browser = CreateBrowser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var response = await browser.PatchAsync(Path, new StringContent(body, Encoding.UTF8, "application/json"));
        await ProjectReadTests.AssertProblemAsync(response, 400, "invalid_request");
        Assert.That(store.Writes, Is.Zero);
    }

    [Test]
    public async Task LifecycleRejectsBodiesAndMissingOrInvalidAntiforgery()
    {
        var store = new Store();
        await using var app = CreateFactory(store);
        using var browser = CreateBrowser(app, Owner);
        using var missing = await browser.PostAsync(Path + "/archive", null);
        await ProjectReadTests.AssertProblemAsync(missing, 400, "invalid_antiforgery");
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var body = await browser.PostAsJsonAsync(Path + "/restore", new { archivedAt = Timestamp });
        await ProjectReadTests.AssertProblemAsync(body, 400, "invalid_request");
        browser.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", "invalid-fixture-token");
        using var invalid = await browser.PatchAsJsonAsync(Path, new { name = "blocked" });
        await ProjectReadTests.AssertProblemAsync(invalid, 400, "invalid_antiforgery");
        Assert.That(store.Writes, Is.Zero);
    }

    [Test]
    public async Task InvalidAuthenticationAndInsecureRequestsNeverMutate()
    {
        var store = new Store();
        await using var app = CreateFactory(store);
        using var anonymous = CreateBrowser(app, null);
        using var invalid = CreateBrowser(app, " ");
        using var insecure = CreateBrowser(app, Owner, "http");
        foreach (var client in new[] { anonymous, invalid, insecure })
        {
            using var response = await client.PostAsync(Path + "/restore", null);
            await ProjectReadTests.AssertProblemAsync(response, 401, "authentication_required");
        }

        Assert.That(store.Writes, Is.Zero);
    }

    [Test]
    public async Task MissingMalformedAndCrossOwnerCommandsReceiveTheSameProblem()
    {
        var store = new Store();
        await using var app = CreateFactory(store);
        using var other = CreateBrowser(app, "another-owner");
        await SessionTests.RefreshAntiforgeryAsync(other);
        using var rename = await other.PatchAsJsonAsync(Path, new { name = "blocked" });
        using var archive = await other.PostAsync(Path + "/archive", null);
        using var restore = await other.PostAsync(Path + "/restore", null);
        using var missing = await other.PostAsync($"/api/projects/{Guid.NewGuid():D}/archive", null);
        using var malformed = await other.PostAsync("/api/projects/malformed/restore", null);
        foreach (var response in new[] { rename, archive, restore, missing, malformed })
        {
            await ProjectReadTests.AssertProblemAsync(response, 404, "project_not_found");
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.That(problem.RootElement.GetProperty("title").GetString(), Is.EqualTo("Project not found."));
        }

        Assert.That(store.Writes, Is.Zero);
    }

    [Test]
    public async Task ProviderFailureUsesSanitizedPlatformProblem()
    {
        var store = new Store { Failure = new DbUpdateException("synthetic diagnostic") };
        await using var app = CreateFactory(store);
        using var browser = CreateBrowser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var response = await browser.PostAsync(Path + "/archive", null);
        await ProjectReadTests.AssertProblemAsync(response, 503, "platform_unavailable");
    }

    internal static async Task CheckDetailsAsync(HttpResponseMessage response, string name, DateTime? archivedAt, Guid? expectedId = null,
        DateTime? createdAt = null)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        using var details = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var row = details.RootElement;
        Assert.That(row.EnumerateObject().Select(field => field.Name), Is.EquivalentTo(new[] { "id", "name", "createdAt", "archivedAt" }));
        Assert.That(row.GetProperty("id").GetGuid(), Is.EqualTo(expectedId ?? Id));
        Assert.That(row.GetProperty("name").GetString(), Is.EqualTo(name));
        Assert.That(row.GetProperty("createdAt").GetDateTime(), Is.EqualTo(createdAt ?? Timestamp));
        if (archivedAt is { } timestamp)
        {
            Assert.That(row.GetProperty("archivedAt").GetDateTime(), Is.EqualTo(timestamp));
            Assert.That(row.GetProperty("archivedAt").GetDateTime().Kind, Is.EqualTo(DateTimeKind.Utc));
        }
        else
        {
            Assert.That(row.GetProperty("archivedAt").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(Store store) =>
        RegistrationTests.CreatePlatformFactory(NoDatabase, configure: services =>
        {
            services.Configure<IdentityOptions>(options => options.ClaimsIdentity.UserIdClaimType = CurrentUserTests.IdClaim);
            services.RemoveAll<IProjectLifecyclePersistence>();
            services.RemoveAll<IProjectAccessReader>();
            services.RemoveAll<IManagedProjectReader>();
            services.RemoveAll<IApiProjectReader>();
            services.AddSingleton<IProjectLifecyclePersistence>(store);
            services.AddSingleton<IProjectAccessReader>(store);
            services.AddSingleton<IManagedProjectReader>(store);
            services.AddSingleton<IApiProjectReader>(store);
        });

    private static HttpClient CreateBrowser(WebApplicationFactory<Program> app, string? owner, string scheme = "https")
    {
        var browser = app.CreateClient(new() { BaseAddress = new Uri($"{scheme}://localhost"), AllowAutoRedirect = false });
        if (owner is not null)
        {
            browser.DefaultRequestHeaders.Add("Cookie", CurrentUserTests.Ticket(app, owner));
        }

        return browser;
    }

    private sealed class Store : IProjectLifecyclePersistence, IProjectAccessReader, IManagedProjectReader, IApiProjectReader
    {
        private ProjectDetails project = new(Id, "Fixture", Timestamp, null);
        internal int Writes { get; private set; }
        internal Exception? Failure { get; init; }

        public Task<ProjectChangeResult> RenameAsync(string owner, Guid id, string name, CancellationToken token) =>
            Write(owner, id, project.ArchivedAt is null ? project with { Name = name } : null);

        public Task<ProjectChangeResult> ArchiveAsync(string owner, Guid id, CancellationToken token) =>
            Write(owner, id, project with { ArchivedAt = project.ArchivedAt ?? Timestamp.AddMinutes(1) });

        public Task<ProjectChangeResult> RestoreAsync(string owner, Guid id, CancellationToken token) =>
            Write(owner, id, project with { ArchivedAt = null });

        private Task<ProjectChangeResult> Write(string owner, Guid id, ProjectDetails? next)
        {
            Writes++;
            Assert.That((owner, id), Is.EqualTo((Owner, Id)));
            if (Failure is { } failure)
            {
                return Task.FromException<ProjectChangeResult>(failure);
            }

            if (next is null)
            {
                return Task.FromResult(new ProjectChangeResult(ProjectChangeStatus.Archived));
            }

            var status = next == project ? ProjectChangeStatus.Unchanged : ProjectChangeStatus.Updated;
            project = next;
            return Task.FromResult(new ProjectChangeResult(status, project));
        }

        public Task<ProjectAccessMetadata?> FindOwnedAsync(string owner, Guid id, CancellationToken token) =>
            Task.FromResult(owner == Owner && id == Id ? new ProjectAccessMetadata(Id, project.ArchivedAt is not null) : null);

        public Task<ProjectDetails?> FindDetailsAsync(string owner, Guid id, CancellationToken token) =>
            Task.FromResult(owner == Owner && id == Id ? project : null);

        public Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string owner, ProjectPageQuery query, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ProjectDetails>>(owner == Owner && (query.State == ProjectStateFilter.All ||
                (query.State == ProjectStateFilter.Archived) == (project.ArchivedAt is not null)) ? [project] : []);

        public Task<IReadOnlyList<ApiProject>> ReadAsync(string owner, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ApiProject>>(owner == Owner ? [new ApiProject { Id = Id, Name = project.Name }] : []);
    }
}
