using System.Buffers.Binary;
using System.Net;
using System.Text.Json;
using BolaDetector.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed class ProjectReadTests
{
    private const string Owner = "fixture-project-owner";
    private const string Other = "fixture-project-other";
    private const string NoDatabase = "Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1";
    private const string Managed = "/api/projects?view=managed";
    private static readonly DateTime Timestamp = new(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly ProjectDetails Archived = new(Guid.Parse("f0000000-0000-0000-0000-000000000001"), "Café", Timestamp, Timestamp);
    private static readonly ProjectDetails Active = new(Guid.Parse("10000000-0000-0000-0000-000000000001"), "Café", Timestamp, null);

    [Test]
    public async Task ManagedViewBindsDefaultsAndReturnsBoundedPagesWithStateBoundCursors()
    {
        var reader = new Reader();
        await using var factory = CreateFactory(reader);
        using var owner = CreateBrowser(factory, Owner);
        using var anonymousOwner = CreateBrowser(factory, "fixture-no-projects");
        var defaults = await ReadPageAsync(owner, Managed);
        Assert.That(defaults.Ids, Is.EqualTo(new[] { Archived.Id, Active.Id }));
        Assert.That(reader.LastQuery?.Limit, Is.EqualTo(25));
        Assert.That(defaults.Cursor, Is.Null);

        var first = await ReadPageAsync(owner, Managed + "&limit=1");
        Assert.That(first.Ids, Is.EqualTo(new[] { Archived.Id }));
        Assert.That(first.Cursor, Is.Not.Null);
        var next = await ReadPageAsync(owner, Managed + "&limit=1&cursor=" + first.Cursor);
        Assert.That(next.Ids, Is.EqualTo(new[] { Active.Id }));
        Assert.That(next.Cursor, Is.Null);

        using var mismatched = await owner.GetAsync(Managed + "&state=active&cursor=" + first.Cursor);
        await AssertProblemAsync(mismatched, 400, "invalid_request");
        var empty = await ReadPageAsync(anonymousOwner, Managed + "&cursor=" + first.Cursor);
        Assert.That(empty.Ids, Is.Empty);
        Assert.That(empty.Cursor, Is.Null);
        Assert.That((await ReadPageAsync(owner, Managed + "&state=active&limit=100")).Ids, Is.EqualTo(new[] { Active.Id }));
        Assert.That((await ReadPageAsync(owner, Managed + "&state=archived")).Ids, Is.EqualTo(new[] { Archived.Id }));
    }

    [Test]
    public async Task MalformedCursorBoundariesReturnBadRequestBeforeReadingProjects()
    {
        var reader = new Reader();
        await using var factory = CreateFactory(reader);
        using var browser = CreateBrowser(factory, Owner);
        var bytes = new byte[26];
        bytes[0] = 1;
        foreach (var (ticks, id) in new[]
        {
            (-1L, Active.Id), (long.MaxValue, Active.Id), (0L, Active.Id),
            (Timestamp.Ticks + 1, Active.Id), (Timestamp.Ticks, Guid.Empty)
        })
        {
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(2), ticks);
            id.TryWriteBytes(bytes.AsSpan(10), bigEndian: true, out _);
            using var response = await browser.GetAsync(Managed + "&cursor=" + WebEncoders.Base64UrlEncode(bytes));
            await AssertProblemAsync(response, 400, "invalid_request");
        }

        Assert.That(reader.LastQuery, Is.Null);
    }

    [TestCase("view=invalid")]
    [TestCase("view=managed&view=managed")]
    [TestCase("view=managed&state=Active")]
    [TestCase("view=managed&state=all&state=active")]
    [TestCase("view=managed&limit=0")]
    [TestCase("view=managed&limit=-1")]
    [TestCase("view=managed&limit=101")]
    [TestCase("view=managed&limit=2147483648")]
    [TestCase("view=managed&limit=NaN")]
    [TestCase("view=managed&limit=1&limit=2")]
    [TestCase("view=managed&cursor=")]
    [TestCase("view=managed&cursor=invalid")]
    [TestCase("view=managed&offset=1")]
    [TestCase("view=managed&sort=name")]
    [TestCase("view=managed&search=test")]
    [TestCase("view=managed&ownerId=other")]
    public async Task InvalidManagementQueryNeverReadsTheStore(string parameters)
    {
        var reader = new Reader();
        await using var factory = CreateFactory(reader);
        using var browser = CreateBrowser(factory, Owner);
        using var response = await browser.GetAsync("/api/projects?" + parameters);
        await AssertProblemAsync(response, 400, "invalid_request");
        Assert.That(reader.LastQuery, Is.Null);
    }

    [Test]
    public async Task OwnerCanReadBothStatesAndOtherMissingAndMalformedProjectsAreIndistinguishable()
    {
        var reader = new Reader();
        await using var factory = CreateFactory(reader);
        using var owner = CreateBrowser(factory, Owner);
        using var other = CreateBrowser(factory, Other);
        foreach (var project in new[] { Active, Archived })
        {
            using var response = await owner.GetAsync($"/api/projects/{project.Id:D}");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            CheckDetails(json.RootElement, project);
        }

        using var inaccessible = await other.GetAsync($"/api/projects/{Archived.Id:D}");
        using var missing = await other.GetAsync($"/api/projects/{Guid.NewGuid():D}");
        using var malformed = await other.GetAsync("/api/projects/malformed");
        using var empty = await other.GetAsync($"/api/projects/{Guid.Empty:D}");
        using var padded = await owner.GetAsync($"/api/projects/%20{Archived.Id:D}");
        foreach (var response in new[] { inaccessible, missing, malformed, empty, padded })
        {
            await AssertProblemAsync(response, 404, "project_not_found");
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.That(json.RootElement.GetProperty("title").GetString(), Is.EqualTo("Project not found."));
        }

        Assert.That(reader.DetailsCalls, Is.EqualTo(4));
    }

    [Test]
    public async Task AnonymousMalformedIdentityAndInsecureRequestsNeverReachProjectReads()
    {
        var reader = new Reader();
        await using var factory = CreateFactory(reader);
        foreach (var (id, scheme) in new[] { ((string?)null, "https"), (" ", "https"), (Owner, "http") })
        {
            using var browser = CreateBrowser(factory, id, scheme);
            using var list = await browser.GetAsync(Managed);
            using var details = await browser.GetAsync($"/api/projects/{Archived.Id:D}");
            await AssertProblemAsync(list, 401, "authentication_required");
            await AssertProblemAsync(details, 401, "authentication_required");
        }

        Assert.That(reader.LastQuery, Is.Null);
        Assert.That(reader.DetailsCalls, Is.Zero);
    }

    [Test]
    public async Task ProjectStoreFailuresUseTheSanitizedPlatformResponse()
    {
        var reader = new Reader { Failure = new DbUpdateException("synthetic diagnostic") };
        await using var factory = CreateFactory(reader);
        using var browser = CreateBrowser(factory, Owner);
        using var list = await browser.GetAsync(Managed);
        using var details = await browser.GetAsync($"/api/projects/{Archived.Id:D}");
        await AssertProblemAsync(list, 503, "platform_unavailable");
        await AssertProblemAsync(details, 503, "platform_unavailable");
    }

    internal static async Task<(Guid[] Ids, string? Cursor)> ReadPageAsync(HttpClient browser, string path)
    {
        using var response = await browser.GetAsync(path);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.EnumerateObject().Select(field => field.Name), Is.EquivalentTo(new[] { "items", "nextCursor" }));
        var items = json.RootElement.GetProperty("items").EnumerateArray().Select(row =>
        {
            Assert.That(row.EnumerateObject().Select(field => field.Name),
                Is.EquivalentTo(new[] { "id", "name", "createdAt", "archivedAt" }));
            Assert.That(row.GetProperty("createdAt").GetDateTime().Kind, Is.EqualTo(DateTimeKind.Utc));
            return row.GetProperty("id").GetGuid();
        }).ToArray();
        return (items, json.RootElement.GetProperty("nextCursor").GetString());
    }

    internal static async Task AssertProblemAsync(HttpResponseMessage response, int status, string code)
    {
        Assert.That((int)response.StatusCode, Is.EqualTo(status));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(response.Headers.Location, Is.Null);
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(body, Does.Not.Contain("synthetic diagnostic"));
        using var json = JsonDocument.Parse(body);
        Assert.That(json.RootElement.GetProperty("code").GetString(), Is.EqualTo(code));
    }

    private static void CheckDetails(JsonElement row, ProjectDetails project)
    {
        Assert.That(row.EnumerateObject().Select(field => field.Name), Is.EquivalentTo(new[] { "id", "name", "createdAt", "archivedAt" }));
        Assert.That(row.GetProperty("id").GetGuid(), Is.EqualTo(project.Id));
        Assert.That(row.GetProperty("name").GetString(), Is.EqualTo(project.Name));
        Assert.That(row.GetProperty("createdAt").GetDateTime(), Is.EqualTo(project.CreatedAt));
        DateTime? archived = row.GetProperty("archivedAt").ValueKind == JsonValueKind.Null ? null : row.GetProperty("archivedAt").GetDateTime();
        Assert.That(archived, Is.EqualTo(project.ArchivedAt));
    }

    private static WebApplicationFactory<Program> CreateFactory(Reader reader) =>
        RegistrationTests.CreatePlatformFactory(NoDatabase, configure: services =>
        {
            services.Configure<IdentityOptions>(options => options.ClaimsIdentity.UserIdClaimType = CurrentUserTests.IdClaim);
            services.RemoveAll<IManagedProjectReader>();
            services.AddSingleton<IManagedProjectReader>(reader);
        });

    private static HttpClient CreateBrowser(WebApplicationFactory<Program> factory, string? owner, string scheme = "https")
    {
        var browser = factory.CreateClient(new() { BaseAddress = new Uri($"{scheme}://localhost"), AllowAutoRedirect = false });
        if (owner is not null)
        {
            browser.DefaultRequestHeaders.Add("Cookie", CurrentUserTests.Ticket(factory, owner));
        }

        return browser;
    }

    private sealed class Reader : IManagedProjectReader
    {
        internal ProjectPageQuery? LastQuery { get; private set; }
        internal int DetailsCalls { get; private set; }
        internal Exception? Failure { get; init; }

        public Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string trustedOwnerId, ProjectPageQuery query, CancellationToken cancellationToken)
        {
            LastQuery = query;
            if (Failure is { } failure)
            {
                return Task.FromException<IReadOnlyList<ProjectDetails>>(failure);
            }

            IEnumerable<ProjectDetails> projects = trustedOwnerId == Owner ? [Archived, Active] : [];
            projects = query.State switch
            {
                ProjectStateFilter.Archived => projects.Where(project => project.ArchivedAt.HasValue),
                ProjectStateFilter.Active => projects.Where(project => !project.ArchivedAt.HasValue),
                _ => projects
            };
            if (query.After is { } after)
            {
                projects = projects.Where(project => project.Id.CompareTo(after.Id) < 0);
            }

            return Task.FromResult<IReadOnlyList<ProjectDetails>>(projects.Take(query.Limit + 1).ToArray());
        }

        public Task<ProjectDetails?> FindDetailsAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken)
        {
            DetailsCalls++;
            return Failure is { } failure
                ? Task.FromException<ProjectDetails?>(failure)
                : Task.FromResult(trustedOwnerId == Owner
                    ? new[] { Archived, Active }.SingleOrDefault(project => project.Id == projectId)
                    : null);
        }
    }
}
