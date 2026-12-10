using System.Security.Cryptography;
using System.Text;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

[TestFixture]
public sealed class ManageOpenApiSpecificationsTests
{
    private const string Owner = "opaque-platform-owner";
    private static readonly Guid Project = Guid.NewGuid();
    private const string Json = """{"openapi":"3.0.3","info":{"title":"Fixture","version":"1"},"paths":{}}""";
    private const string Yaml = "openapi: 3.0.3\r\ninfo: {title: Fixture, version: '1'}\r\npaths: {}\r\n";

    [TestCase(OpenApiDocumentFormat.Json, Json, SpecificationUploadStatus.Created)]
    [TestCase(OpenApiDocumentFormat.Yaml, "\uFEFF" + Yaml, SpecificationUploadStatus.Existing)]
    [TestCase(OpenApiDocumentFormat.Json, Json, SpecificationUploadStatus.Archived)]
    [TestCase(OpenApiDocumentFormat.Json, Json, SpecificationUploadStatus.Missing)]
    public async Task UploadPreservesBytesDigestScopeAndStoreOutcome(OpenApiDocumentFormat format, string input,
        SpecificationUploadStatus status)
    {
        var store = new Store(status);
        var bytes = Encoding.UTF8.GetBytes(input);
        using var cancellation = new CancellationTokenSource();
        var result = await new ManageOpenApiSpecifications(new OpenApiImporter(), store)
            .UploadAsync(Owner, Project, format, bytes, cancellation.Token);
        Assert.That(result.Status, Is.EqualTo(status));
        Assert.That(store.Scope, Is.EqualTo((Owner, Project, cancellation.Token)));
        Assert.That(store.Specification!.Format, Is.EqualTo(format));
        Assert.That(store.Specification.Content, Is.EqualTo(bytes));
        Assert.That(store.Specification.Digest, Is.EqualTo(SHA256.HashData(bytes)));
    }

    [TestCase("{\"openapi\":\"3.1.0\",\"info\":{\"title\":\"Fixture\",\"version\":\"1\"},\"paths\":{}}", "OA_VERSION")]
    [TestCase("{", "OA_SYNTAX")]
    [TestCase(Json, "OA_SENSITIVE_CONTENT")]
    public async Task InspectorFailuresDoNotReachPersistence(string document, string code)
    {
        if (code == "OA_SENSITIVE_CONTENT")
        {
            document = document.Replace("\"paths\":{}", "\"paths\":{},\"x-example\":{\"password\":\"synthetic-private-value\"}",
                StringComparison.Ordinal);
        }

        var store = new Store(SpecificationUploadStatus.Created);
        var result = await new ManageOpenApiSpecifications(new OpenApiImporter(), store)
            .UploadAsync(Owner, Project, OpenApiDocumentFormat.Json, Encoding.UTF8.GetBytes(document), default);
        Assert.That(result.Status, Is.EqualTo(SpecificationUploadStatus.Invalid));
        Assert.That(result.Diagnostics!.Select(item => item.Code), Does.Contain(code));
        Assert.That(store.Scope, Is.Null);
    }

    [Test]
    public async Task ByteLimitsStrictEncodingAndCancellationPrecedePersistence()
    {
        var store = new Store(SpecificationUploadStatus.Created);
        var useCase = new ManageOpenApiSpecifications(new OpenApiImporter(), store);
        foreach (var (bytes, code) in new[]
        {
            (Array.Empty<byte>(), "OA_EMPTY"),
            (new byte[] { 0xff }, "OA_ENCODING"),
            (new byte[ManageOpenApiSpecifications.MaximumBytes + 1], "OA_LIMIT")
        })
        {
            var result = await useCase.UploadAsync(Owner, Project, OpenApiDocumentFormat.Json, bytes, default);
            Assert.That(result.Diagnostics!.Single().Code, Is.EqualTo(code));
        }

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await useCase.UploadAsync(Owner, Project, OpenApiDocumentFormat.Json, Encoding.UTF8.GetBytes(Json), new CancellationToken(true)));
        Assert.That(store.Scope, Is.Null);
    }

    private sealed class Store(SpecificationUploadStatus status) : IOpenApiSpecificationStore
    {
        internal (string Owner, Guid Project, CancellationToken Token)? Scope { get; private set; }
        internal PreparedOpenApiSpecification? Specification { get; private set; }

        public Task<SpecificationUploadResult> AppendAsync(string owner, Guid project, PreparedOpenApiSpecification specification,
            CancellationToken token)
        {
            Scope = (owner, project, token);
            Specification = specification;
            return Task.FromResult(new SpecificationUploadResult(status));
        }

        public Task<IReadOnlyList<SpecificationVersion>> ReadVersionsAsync(string owner, Guid project, uint? before, int take,
            CancellationToken token) => throw new NotSupportedException();
        public Task<SpecificationVersion?> ReadVersionAsync(string owner, Guid project, uint version, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<SpecificationContent?> ReadContentAsync(string owner, Guid project, uint version, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
