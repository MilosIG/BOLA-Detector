using System.Net;
using System.Text;
using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed class AuthorizationModelApiTests
{
    private const string NoDatabase = "Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1";
    private const string Owner = "fixture-platform-owner";
    private static readonly Guid Id = Guid.NewGuid();
    private static readonly string Route = $"/api/projects/{Id:D}/authorization-models";
    private static readonly DateTime Created = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    internal const string Json = """
        {"identities":[{"name":"owner","identity":{"id":"00000000-0000-0000-0000-000000000001","organizationId":"00000000-0000-0000-0000-000000000002","role":"member","credentialReference":"env:FIXTURE"}}],"resources":[{"id":"fixture","ownerId":"00000000-0000-0000-0000-000000000001","organizationId":"00000000-0000-0000-0000-000000000002","resourceType":"document"}],"operations":[{"operation":{"operationId":"read","method":"GET","path":"/documents/{id}"},"resourceType":"document","action":"read"}],"rules":[{"resourceType":"document","action":"read","requireOwner":true,"requireSameOrganization":true}]}
        """;

    [Test]
    public async Task ValidateCreateDuplicateListAndRetrievePreserveScopeAndModel()
    {
        var store = new Store();
        await using var app = Factory(store);
        using var browser = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var validated = await SubmitAsync(browser, Route + "/validate", Envelope(Json));
        Assert.That(validated.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await validated.Content.ReadAsStringAsync(), Is.EqualTo("{\"valid\":true}"));
        Assert.That(store.Rows, Is.Empty);
        using var created = await SubmitAsync(browser, Route, Envelope(Json));
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(created.Headers.Location?.OriginalString, Is.EqualTo(Route + "/1"));
        Assert.That(created.Headers.CacheControl?.NoStore, Is.True);
        using var duplicate = await SubmitAsync(browser, Route, Envelope(Json));
        Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(store.Rows, Has.Count.EqualTo(1));
        using var distinct = await SubmitAsync(browser, Route, Envelope(Json.Replace("\"member\"", "\"admin\"", StringComparison.Ordinal)));
        Assert.That(distinct.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var list = await browser.GetAsync(Route + "?limit=1");
        using var page = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.That(page.RootElement.GetProperty("nextBeforeVersion").GetUInt32(), Is.EqualTo(2));
        Assert.That(page.RootElement.GetProperty("items")[0].TryGetProperty("model", out _), Is.False);
        using var next = await browser.GetAsync(Route + "?limit=1&beforeVersion=2");
        using var tail = JsonDocument.Parse(await next.Content.ReadAsStringAsync());
        Assert.That(tail.RootElement.GetProperty("nextBeforeVersion").ValueKind, Is.EqualTo(JsonValueKind.Null));
        store.Archived = true;
        using var archived = await SubmitAsync(browser, Route, Envelope(Json));
        await ProjectReadTests.AssertProblemAsync(archived, 409, "project_archived");
        using var read = await browser.GetAsync(created.Headers.Location);
        Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var version = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
        Assert.That(version.RootElement.GetProperty("schemaVersion").GetUInt16(), Is.EqualTo(1));
        Assert.That(version.RootElement.GetProperty("model").GetProperty("rules")[0].GetProperty("requireOwner").GetBoolean(), Is.True);
        store.Archived = false;
        using var restored = await SubmitAsync(browser, Route, Envelope(Json.Replace("\"member\"", "\"viewer\"", StringComparison.Ordinal)));
        Assert.That(restored.StatusCode, Is.EqualTo(HttpStatusCode.Created));
    }

    [TestCase("{", 400, "invalid_request")]
    [TestCase("{\"schemaVersion\":1,\"schemaVersion\":1,\"model\":{}}", 400, "invalid_request")]
    [TestCase("{\"schemaVersion\":2,\"model\":{}}", 422, "invalid_document")]
    [TestCase("{\"schemaVersion\":1,\"model\":{}}", 422, "invalid_document")]
    [TestCase("{\"schemaVersion\":1,\"model\":{\"rules\":[],\"rules\":[]}}", 422, "invalid_document")]
    public async Task InvalidRequestsNeverWrite(string json, int status, string code)
    {
        var store = new Store();
        await using var app = Factory(store);
        using var browser = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var response = await SubmitAsync(browser, Route, json);
        await ProjectReadTests.AssertProblemAsync(response, status, code);
        Assert.That(store.Rows, Is.Empty);
    }

    [Test]
    public async Task CookieScopeAndSafeTransportErrorsAreEnforced()
    {
        var store = new Store { FailWrites = true };
        await using var app = Factory(store);
        using var anonymous = Browser(app, null);
        anonymous.DefaultRequestHeaders.Add("X-Test-User", "owner");
        using var unauthenticated = await anonymous.GetAsync(Route);
        await ProjectReadTests.AssertProblemAsync(unauthenticated, 401, "authentication_required");
        using var other = Browser(app, "foreign-owner");
        await SessionTests.RefreshAntiforgeryAsync(other);
        using var inaccessible = await SubmitAsync(other, Route, Envelope(Json));
        await ProjectReadTests.AssertProblemAsync(inaccessible, 404, "project_not_found");
        using var foreign = await other.GetAsync(Route + "/1");
        await ProjectReadTests.AssertProblemAsync(foreign, 404, "project_not_found");
        using var owner = Browser(app, Owner);
        using var missingToken = await SubmitAsync(owner, Route, Envelope(Json));
        await ProjectReadTests.AssertProblemAsync(missingToken, 400, "invalid_antiforgery");
        await SessionTests.RefreshAntiforgeryAsync(owner);
        using var unsupported = await SubmitAsync(owner, Route, Json, "text/plain");
        await ProjectReadTests.AssertProblemAsync(unsupported, 415, "unsupported_media_type");
        using var oversized = await SubmitAsync(owner, Route, new string('x', ManageAuthorizationModels.MaximumBytes + 1));
        await ProjectReadTests.AssertProblemAsync(oversized, 413, "body_too_large");
        using var missing = await owner.GetAsync(Route + "/0");
        await ProjectReadTests.AssertProblemAsync(missing, 404, "version_not_found");
        using var failure = await SubmitAsync(owner, Route, Envelope(Json));
        await ProjectReadTests.AssertProblemAsync(failure, 503, "platform_unavailable");
    }

    [Test]
    public void DuplicateVerificationToleratesMySqlObjectNormalizationAndPreservesArrayOrder()
    {
        Assert.That(AuthorizationModelRows.Matches("{\"b\": [1, 2], \"a\": true}", "{\"a\":true,\"b\":[1,2]}"), Is.True);
        Assert.That(AuthorizationModelRows.Matches("{\"a\":true,\"b\":[2,1]}", "{\"a\":true,\"b\":[1,2]}"), Is.False);
    }

    internal static string Envelope(string json) => "{\"schemaVersion\":1,\"model\":" + json + "}";

    internal static async Task<HttpResponseMessage> SubmitAsync(HttpClient browser, string route, string json,
        string type = "application/json", CancellationToken token = default)
    {
        using var body = new StringContent(json, Encoding.UTF8, type);
        return await browser.PostAsync(route, body, token);
    }

    private static WebApplicationFactory<Program> Factory(Store store) =>
        RegistrationTests.CreatePlatformFactory(NoDatabase, configure: services =>
        {
            services.Configure<IdentityOptions>(options => options.ClaimsIdentity.UserIdClaimType = CurrentUserTests.IdClaim);
            services.RemoveAll<IAuthorizationModelStore>();
            services.RemoveAll<IProjectAccessReader>();
            services.RemoveAll<IManagedProjectReader>();
            services.AddSingleton<IAuthorizationModelStore>(store);
            services.AddSingleton<IProjectAccessReader>(store);
            services.AddSingleton<IManagedProjectReader>(store);
        });

    private static HttpClient Browser(WebApplicationFactory<Program> app, string? owner)
    {
        var browser = app.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        if (owner is not null)
        {
            browser.DefaultRequestHeaders.Add("Cookie", CurrentUserTests.Ticket(app, owner));
        }

        return browser;
    }

    private sealed class Store : IAuthorizationModelStore, IProjectAccessReader, IManagedProjectReader
    {
        internal List<StoredAuthorizationModel> Rows { get; } = [];
        internal bool Archived { get; set; }
        internal bool FailWrites { get; init; }

        public Task<ModelWriteResult> AppendAsync(string owner, Guid id, PreparedAuthorizationModel model, CancellationToken token)
        {
            Assert.That((owner, id), Is.EqualTo((Owner, Id)));
            if (FailWrites)
            {
                return Task.FromException<ModelWriteResult>(new DbUpdateException("synthetic diagnostic"));
            }

            var digest = Convert.ToHexString(model.Digest.AsSpan()).ToLowerInvariant();
            if (Rows.SingleOrDefault(row => row.Version.ContentSha256 == digest) is { } existing)
            {
                return Task.FromResult(new ModelWriteResult(ModelWriteStatus.Existing, existing.Version));
            }

            var version = new ModelVersion(id, (uint)Rows.Count + 1, model.SchemaVersion, Created, digest);
            Rows.Add(new(version, model.Json));
            return Task.FromResult(new ModelWriteResult(ModelWriteStatus.Created, version));
        }

        public Task<IReadOnlyList<ModelVersion>> ReadVersionsAsync(string owner, Guid id, uint? before, int take, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ModelVersion>>(Rows.Select(row => row.Version)
                .Where(version => before is null || version.Version < before).OrderByDescending(version => version.Version).Take(take).ToArray());
        public Task<StoredAuthorizationModel?> ReadAsync(string owner, Guid id, uint version, CancellationToken token) =>
            Task.FromResult(Rows.SingleOrDefault(row => row.Version.Version == version));
        public Task<ProjectAccessMetadata?> FindOwnedAsync(string owner, Guid id, CancellationToken token) =>
            Task.FromResult(owner == Owner && id == Id ? new ProjectAccessMetadata(Id, Archived) : null);
        public Task<ProjectDetails?> FindDetailsAsync(string owner, Guid id, CancellationToken token) =>
            Task.FromResult(owner == Owner && id == Id ? new ProjectDetails(Id, "Fixture", Created, Archived ? Created : null) : null);
        public Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string owner, ProjectPageQuery query, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
