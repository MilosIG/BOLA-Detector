using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed class OpenApiSpecificationTests
{
    internal const string Json = """{"openapi":"3.0.3","info":{"title":"Fixture","version":"1"},"paths":{}}""";
    internal const string Yaml = "openapi: 3.0.3\r\ninfo: {title: Fixture, version: '1'}\r\npaths: {}\r\n";
    private const string Owner = "opaque-specification-owner";
    private const string NoDatabase = "Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1";
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid OtherProject = Guid.NewGuid();
    private static readonly string Path = $"/api/projects/{Project:D}/openapi-specifications";
    private static readonly DateTime Timestamp = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task UploadListAndDownloadPreserveExactBytesAndProjectScope()
    {
        var store = new Store();
        await using var app = CreateFactory(store);
        using var browser = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        var jsonBytes = Encoding.UTF8.GetBytes(Json);
        using var created = await UploadAsync(browser, Path, jsonBytes, "application/json");
        await CheckVersionAsync(created, HttpStatusCode.Created, Project, 1, "json", jsonBytes);
        Assert.That(created.Headers.Location?.OriginalString, Is.EqualTo(Path + "/1"));
        using var duplicate = await UploadAsync(browser, Path, jsonBytes, "application/json");
        await CheckVersionAsync(duplicate, HttpStatusCode.OK, Project, 1, "json", jsonBytes);
        var yamlBytes = Encoding.UTF8.GetBytes("\uFEFF" + Yaml);
        using var yaml = await UploadAsync(browser, Path, yamlBytes, "application/yaml");
        await CheckVersionAsync(yaml, HttpStatusCode.Created, Project, 2, "yaml", yamlBytes);
        using var details = await browser.GetAsync(yaml.Headers.Location);
        await CheckVersionAsync(details, HttpStatusCode.OK, Project, 2, "yaml", yamlBytes);
        using var download = await browser.GetAsync(Path + "/2/content");
        Assert.That(download.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(download.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(download.Headers.GetValues("X-Content-Type-Options").Single(), Is.EqualTo("nosniff"));
        Assert.That(download.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/yaml"));
        Assert.That(download.Content.Headers.ContentDisposition?.DispositionType, Is.EqualTo("attachment"));
        Assert.That(await download.Content.ReadAsByteArrayAsync(), Is.EqualTo(yamlBytes));

        using var list = await browser.GetAsync(Path + "?limit=1");
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(list.Headers.CacheControl?.NoStore, Is.True);
        using var first = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.That(first.RootElement.GetProperty("items")[0].GetProperty("version").GetUInt32(), Is.EqualTo(2));
        Assert.That(first.RootElement.GetProperty("nextBeforeVersion").GetUInt32(), Is.EqualTo(2));
        using var next = await browser.GetAsync(Path + "?limit=1&beforeVersion=2");
        using var second = JsonDocument.Parse(await next.Content.ReadAsStringAsync());
        Assert.That(second.RootElement.GetProperty("items")[0].GetProperty("version").GetUInt32(), Is.EqualTo(1));
        Assert.That(second.RootElement.GetProperty("nextBeforeVersion").ValueKind, Is.EqualTo(JsonValueKind.Null));
        using var otherProject = await browser.GetAsync($"/api/projects/{OtherProject:D}/openapi-specifications/1/content");
        await ProjectReadTests.AssertProblemAsync(otherProject, 404, "version_not_found");

        store.Archived = true;
        using var denied = await UploadAsync(browser, Path, jsonBytes, "application/json");
        await ProjectReadTests.AssertProblemAsync(denied, 409, "project_archived");
        using var history = await browser.GetAsync(Path + "/1");
        await CheckVersionAsync(history, HttpStatusCode.OK, Project, 1, "json", jsonBytes);
        using var restored = await browser.PostAsync($"/api/projects/{Project:D}/restore", null);
        Assert.That(restored.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var afterRestore = await UploadAsync(browser, Path, Encoding.UTF8.GetBytes(Json + "\n"), "application/json");
        await CheckVersionAsync(afterRestore, HttpStatusCode.Created, Project, 3, "json", Encoding.UTF8.GetBytes(Json + "\n"));
    }

    [TestCase("", "OA_EMPTY")]
    [TestCase("{", "OA_SYNTAX")]
    [TestCase("{\"openapi\":\"3.1.0\",\"info\":{\"title\":\"Fixture\",\"version\":\"1\"},\"paths\":{}}", "OA_VERSION")]
    [TestCase("{\"openapi\":\"3.0.3\",\"info\":{\"title\":\"Fixture\",\"version\":\"1\"},\"paths\":{},\"x-fixture\":{\"$ref\":\"https://example.invalid/spec\"}}", "OA_EXTERNAL_REFERENCE")]
    public async Task InvalidDocumentsReturnSafeDiagnosticsBeforePersistence(string document, string diagnostic)
    {
        var store = new Store();
        await using var app = CreateFactory(store);
        using var browser = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var response = await UploadAsync(browser, Path, Encoding.UTF8.GetBytes(document), "application/json");
        await ProjectReadTests.AssertProblemAsync(response, 422, "invalid_document");
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(body, Does.Contain(diagnostic).And.Not.Contain("example.invalid"));
        Assert.That(store.Versions, Is.Empty);
    }

    [Test]
    public async Task LimitsMediaTypeEncodingAndAntiforgeryAreEnforced()
    {
        var store = new Store();
        await using var app = CreateFactory(store);
        using var browser = Browser(app, Owner);
        var bytes = Encoding.UTF8.GetBytes(Json);
        using var missing = await UploadAsync(browser, Path, bytes, "application/json");
        await ProjectReadTests.AssertProblemAsync(missing, 400, "invalid_antiforgery");
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var format = await UploadAsync(browser, Path, bytes, "text/plain");
        await ProjectReadTests.AssertProblemAsync(format, 415, "unsupported_media_type");
        using var encoding = await UploadAsync(browser, Path, [0xff], "application/yaml");
        await ProjectReadTests.AssertProblemAsync(encoding, 422, "invalid_document");
        using var large = await UploadAsync(browser, Path, new byte[ManageOpenApiSpecifications.MaximumBytes + 1], "application/json");
        await ProjectReadTests.AssertProblemAsync(large, 413, "body_too_large");
        using var streamedBody = new UnknownLengthSpecification();
        using var streamed = await browser.PostAsync(Path, streamedBody);
        await ProjectReadTests.AssertProblemAsync(streamed, 413, "body_too_large");
        browser.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", "invalid-fixture-token");
        using var invalid = await UploadAsync(browser, Path, bytes, "application/json");
        await ProjectReadTests.AssertProblemAsync(invalid, 400, "invalid_antiforgery");
        Assert.That(store.Versions, Is.Empty);
    }

    [Test]
    public async Task AuthorizationAndPagingFailuresDoNotExposeSpecifications()
    {
        var store = new Store { Failure = new DbUpdateException("synthetic diagnostic") };
        await using var app = CreateFactory(store);
        foreach (var (id, scheme) in new[] { ((string?)null, "https"), (" ", "https"), (Owner, "http") })
        {
            using var browser = Browser(app, id, scheme);
            using var denied = await browser.GetAsync(Path);
            await ProjectReadTests.AssertProblemAsync(denied, 401, "authentication_required");
        }

        using var other = Browser(app, "other-owner");
        await SessionTests.RefreshAntiforgeryAsync(other);
        using var forbiddenUpload = await UploadAsync(other, Path, Encoding.UTF8.GetBytes(Json), "application/json");
        await ProjectReadTests.AssertProblemAsync(forbiddenUpload, 404, "project_not_found");
        foreach (var target in new[] { Path, Path + "/1", Path + "/1/content", "/api/projects/bad/openapi-specifications" })
        {
            using var denied = await other.GetAsync(target);
            await ProjectReadTests.AssertProblemAsync(denied, 404, "project_not_found");
        }

        using var owner = Browser(app, Owner);
        foreach (var query in new[] { "?limit=101", "?limit=1&limit=2", "?beforeVersion=4294967296", "?offset=1" })
        {
            using var invalid = await owner.GetAsync(Path + query);
            await ProjectReadTests.AssertProblemAsync(invalid, 400, "invalid_request");
        }

        foreach (var selector in new[] { "0", "bad", "4294967296", "5" })
        {
            using var missing = await owner.GetAsync(Path + "/" + selector);
            await ProjectReadTests.AssertProblemAsync(missing, 404, "version_not_found");
        }

        await SessionTests.RefreshAntiforgeryAsync(owner);
        using var failed = await UploadAsync(owner, Path, Encoding.UTF8.GetBytes(Json), "application/json");
        await ProjectReadTests.AssertProblemAsync(failed, 503, "platform_unavailable");
        Assert.That(store.Versions, Is.Empty);
    }

    [Test]
    public void MySqlProviderProjectsSpecificationByteLengthOnTheServer()
    {
        using var context = new BolaDbContext(new DbContextOptionsBuilder<BolaDbContext>()
            .UseMySql(NoDatabase, new MySqlServerVersion(new Version(8, 4, 13))).Options);
        var query = context.Set<OpenapiSpecificationVersionEntity>().Select(row => row.Content.Length).ToQueryString();
        Assert.That(query, Does.Match(@"(?i)\b(?:octet_length|length)\("));
    }

    internal static async Task<HttpResponseMessage> UploadAsync(HttpClient browser, string path, byte[] bytes, string mediaType,
        CancellationToken cancellationToken = default)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new(mediaType);
        return await browser.PostAsync(path, content, cancellationToken);
    }

    private sealed class UnknownLengthSpecification : HttpContent
    {
        public UnknownLengthSpecification() => Headers.ContentType = new("application/json");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(new byte[ManageOpenApiSpecifications.MaximumBytes + 1]).AsTask();
    }

    internal static async Task CheckVersionAsync(HttpResponseMessage response, HttpStatusCode status, Guid project, uint version,
        string format, byte[] bytes)
    {
        Assert.That(response.StatusCode, Is.EqualTo(status));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var row = json.RootElement;
        Assert.That(row.EnumerateObject().Select(field => field.Name),
            Is.EquivalentTo(new[] { "projectId", "version", "createdAt", "contentSha256", "format", "contentLength" }));
        Assert.That(row.GetProperty("projectId").GetGuid(), Is.EqualTo(project));
        Assert.That(row.GetProperty("version").GetUInt32(), Is.EqualTo(version));
        Assert.That(row.GetProperty("format").GetString(), Is.EqualTo(format));
        Assert.That(row.GetProperty("contentLength").GetInt32(), Is.EqualTo(bytes.Length));
        Assert.That(row.GetProperty("contentSha256").GetString(), Is.EqualTo(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()));
        var timestamp = row.GetProperty("createdAt").GetDateTime();
        Assert.That(timestamp.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(timestamp.Ticks % TimeSpan.TicksPerMicrosecond, Is.Zero);
    }

    private static WebApplicationFactory<Program> CreateFactory(Store store) =>
        RegistrationTests.CreatePlatformFactory(NoDatabase, configure: services =>
        {
            services.Configure<IdentityOptions>(options => options.ClaimsIdentity.UserIdClaimType = CurrentUserTests.IdClaim);
            services.RemoveAll<IOpenApiSpecificationStore>();
            services.RemoveAll<IProjectAccessReader>();
            services.RemoveAll<IManagedProjectReader>();
            services.RemoveAll<IProjectLifecyclePersistence>();
            services.AddSingleton<IOpenApiSpecificationStore>(store);
            services.AddSingleton<IProjectAccessReader>(store);
            services.AddSingleton<IManagedProjectReader>(store);
            services.AddSingleton<IProjectLifecyclePersistence>(store);
        });

    private static HttpClient Browser(WebApplicationFactory<Program> app, string? id, string scheme = "https")
    {
        var browser = app.CreateClient(new() { BaseAddress = new Uri($"{scheme}://localhost"), AllowAutoRedirect = false });
        if (id is not null)
        {
            browser.DefaultRequestHeaders.Add("Cookie", CurrentUserTests.Ticket(app, id));
        }

        return browser;
    }

    private sealed class Store : IOpenApiSpecificationStore, IProjectAccessReader, IManagedProjectReader, IProjectLifecyclePersistence
    {
        internal List<(SpecificationVersion Version, byte[] Content)> Versions { get; } = [];
        internal bool Archived { get; set; }
        internal Exception? Failure { get; init; }

        public Task<SpecificationUploadResult> AppendAsync(string owner, Guid project, PreparedOpenApiSpecification spec, CancellationToken token)
        {
            Assert.That(owner, Is.EqualTo(Owner));
            if (Failure is { } failure)
            {
                return Task.FromException<SpecificationUploadResult>(failure);
            }

            var digest = Convert.ToHexString(spec.Digest.AsSpan()).ToLowerInvariant();
            var duplicate = Versions.Select(row => row.Version).SingleOrDefault(row => row.ProjectId == project && row.ContentSha256 == digest);
            if (duplicate is not null)
            {
                return Task.FromResult(new SpecificationUploadResult(SpecificationUploadStatus.Existing, duplicate));
            }

            var version = new SpecificationVersion(project, (uint)Versions.Count + 1, Timestamp, digest,
                spec.Format == OpenApiDocumentFormat.Json ? "json" : "yaml", spec.Content.Length);
            Versions.Add((version, spec.Content.ToArray()));
            return Task.FromResult(new SpecificationUploadResult(SpecificationUploadStatus.Created, version));
        }

        public Task<IReadOnlyList<SpecificationVersion>> ReadVersionsAsync(string owner, Guid project, uint? before, int take,
            CancellationToken token) => Task.FromResult<IReadOnlyList<SpecificationVersion>>(Versions.Select(row => row.Version)
                .Where(row => row.ProjectId == project && (!before.HasValue || row.Version < before.Value))
                .OrderByDescending(row => row.Version).Take(take).ToArray());

        public Task<SpecificationVersion?> ReadVersionAsync(string owner, Guid project, uint version, CancellationToken token) =>
            Task.FromResult(Versions.Select(row => row.Version).SingleOrDefault(row => row.ProjectId == project && row.Version == version));

        public Task<SpecificationContent?> ReadContentAsync(string owner, Guid project, uint version, CancellationToken token) =>
            Task.FromResult(Versions.Where(row => row.Version.ProjectId == project && row.Version.Version == version)
                .Select(row => new SpecificationContent(row.Content, row.Version.Format)).SingleOrDefault());

        public Task<ProjectAccessMetadata?> FindOwnedAsync(string owner, Guid project, CancellationToken token) =>
            Task.FromResult(owner == Owner && (project == Project || project == OtherProject)
                ? new ProjectAccessMetadata(project, Archived) : null);
        public Task<ProjectDetails?> FindDetailsAsync(string owner, Guid project, CancellationToken token) =>
            Task.FromResult(owner == Owner && (project == Project || project == OtherProject)
                ? new ProjectDetails(project, "Fixture", Timestamp, Archived ? Timestamp : null) : null);
        public Task<ProjectChangeResult> RestoreAsync(string owner, Guid project, CancellationToken token)
        {
            Archived = false;
            return Task.FromResult(new ProjectChangeResult(ProjectChangeStatus.Updated, new(project, "Fixture", Timestamp, null)));
        }

        public Task<ProjectChangeResult> RenameAsync(string owner, Guid project, string name, CancellationToken token) => throw new NotSupportedException();
        public Task<ProjectChangeResult> ArchiveAsync(string owner, Guid project, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string owner, ProjectPageQuery query, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
