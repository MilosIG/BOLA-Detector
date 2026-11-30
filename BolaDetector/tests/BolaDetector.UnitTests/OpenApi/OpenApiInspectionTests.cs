using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class OpenApiInspectionTests
{
    private static string Fixture(string extension)
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        return File.ReadAllText(Path.Combine(directory!.FullName, "configs", "openapi-example." + extension));
    }

    [Test]
    public async Task Inspect_WhenEquivalentFormatsAreParsedConcurrently_ProducesEquivalentImmutableMetadata()
    {
        var inspector = new OpenApiImporter();
        var json = Fixture("json");
        var yaml = Fixture("yaml");
        var results = await Task.WhenAll(Task.Run(() => inspector.Inspect(json, OpenApiDocumentFormat.Json)),
            Task.Run(() => inspector.Inspect(yaml, OpenApiDocumentFormat.Yaml)));

        Assert.That(results.Select(item => item.Succeeded), Is.All.True, JsonSerializer.Serialize(results.Select(item => item.Diagnostics)));
        Assert.That(JsonSerializer.Serialize(results[0]), Is.EqualTo(JsonSerializer.Serialize(results[1])));
        var specification = results[0].Specification!;
        Assert.That(specification.OpenApiVersion, Is.EqualTo("3.0.3"));
        Assert.That(specification.Paths.Select(item => item.Template),
            Is.EqualTo(new[] { "/documents/{documentId}", "/documents/{documentId}/attachments" }));
        var changed = specification.Paths.SetItem(0, specification.Paths[0] with { Template = "/other" });
        Assert.That(changed[0].Template, Is.EqualTo("/other"));
        Assert.That(specification.Paths[0].Template, Is.EqualTo("/documents/{documentId}"));
        Assert.That(results[1].Specification!.Paths[0].Template, Is.EqualTo(specification.Paths[0].Template));
    }

    [Test]
    public void Inspect_PreservesOverridesReferencesAndDistinctSecurityModes()
    {
        var result = new OpenApiImporter().Inspect(Fixture("yaml"), OpenApiDocumentFormat.Yaml);
        Assert.That(result.Succeeded, Is.True, JsonSerializer.Serialize(result.Diagnostics));
        var specification = result.Specification!;
        var read = specification.Paths[0].Operations[0];
        Assert.That(read.OperationId, Is.EqualTo("readDocument"));
        Assert.That(read.Parameters.Select(item => item.Origin),
            Is.EqualTo(new[] { OpenApiParameterOrigin.PathItem, OpenApiParameterOrigin.Operation }));
        Assert.That(read.Parameters[0].Reference, Is.EqualTo("#/components/parameters/DocumentId"));
        Assert.That(read.Parameters[0].Required, Is.True);
        Assert.That(read.Parameters[1].Schema!.Format, Is.EqualTo("int64"));
        Assert.That(read.Responses.Select(item => item.Status), Is.EqualTo(new[] { "200", "default" }));
        Assert.That(read.Responses[0].Reference, Is.EqualTo("#/components/responses/DocumentResult"));
        Assert.That(read.Responses[0].Content[0].Schema!.Reference, Is.EqualTo("#/components/schemas/Document"));
        Assert.That(read.SecurityMode, Is.EqualTo(OpenApiSecurityMode.Inherited));
        Assert.That(read.Security.Select(alternative => alternative.Schemes.Single().Scheme), Is.EqualTo(new[] { "bearer", "apiKey" }));
        Assert.That(specification.Paths[0].Operations[1].SecurityMode, Is.EqualTo(OpenApiSecurityMode.ExplicitEmpty));
        var add = specification.Paths[1].Operations.Single();
        Assert.That(add.SecurityMode, Is.EqualTo(OpenApiSecurityMode.Explicit));
        Assert.That(add.Security[0].Schemes, Is.Empty);
        Assert.That(add.Security[1].Schemes.Single().Scopes, Is.EqualTo(new[] { "attachments:write" }));
        Assert.That(add.RequestBody!.Required, Is.True);
        Assert.That(add.RequestBody.Reference, Is.EqualTo("#/components/requestBodies/AttachmentBody"));
        Assert.That(add.RequestBody.Content[0].Schema!.Reference, Is.EqualTo("#/components/schemas/Attachment"));
        var document = specification.Schemas.Single(item => item.Name == "Document");
        Assert.That(document.Properties.Single(item => item.Name == "previous").Schema.Reference, Is.EqualTo("#/components/schemas/Document"));
        Assert.That(specification.SecuritySchemes.Single(item => item.Name == "oauth").Flows.Single().Kind, Is.EqualTo("clientCredentials"));
        Assert.That(specification.SecuritySchemes.Single(item => item.Name == "oidc").OpenIdConnectUrl, Does.EndWith("openid-configuration"));
    }

    [TestCase("empty", "OA_EMPTY")]
    [TestCase("v31", "OA_VERSION")]
    [TestCase("v2", "OA_VERSION")]
    [TestCase("syntax", "OA_SYNTAX")]
    [TestCase("json-syntax", "OA_SYNTAX")]
    [TestCase("info", "OA_STRUCTURE")]
    [TestCase("path-missing", "OA_PATH_PARAMETER")]
    [TestCase("path-not-required", "OA_PATH_PARAMETER")]
    [TestCase("external", "OA_EXTERNAL_REFERENCE")]
    [TestCase("unresolved", "OA_UNRESOLVED_REFERENCE")]
    [TestCase("unknown-pointer", "OA_UNSUPPORTED_REFERENCE")]
    [TestCase("alias", "OA_UNSUPPORTED")]
    [TestCase("limit", "OA_LIMIT")]
    public void Inspect_WhenCannotQualifyInput_ReturnsSafeDiagnostics(string variant, string code)
    {
        var fixture = Fixture("json");
        var text = variant switch
        {
            "empty" => "",
            "v31" => fixture.Replace("3.0.3", "3.1.0", StringComparison.Ordinal),
            "v2" => """{"swagger":"2.0","info":{"title":"Example","version":"1"},"paths":{}}""",
            "syntax" => "openapi: [invalid",
            "json-syntax" => "openapi: 3.0.3",
            "info" => """{"openapi":"3.0.3","paths":{}}""",
            "path-missing" => fixture.Replace("{documentId}", "{other}", StringComparison.Ordinal),
            "path-not-required" => fixture.Replace("\"required\": true", "\"required\": false", StringComparison.Ordinal),
            "external" => fixture.Replace("#/components/responses/DocumentResult", "https://secret.example.invalid/spec.yaml", StringComparison.Ordinal),
            "unresolved" => fixture.Replace("#/components/schemas/Document", "#/components/schemas/Missing", StringComparison.Ordinal),
            "unknown-pointer" => fixture.Replace("#/components/schemas/Document", "#/paths/other", StringComparison.Ordinal),
            "alias" => "info: &info {title: Sample, version: '1'}\nopenapi: 3.0.3\npaths: {}",
            _ => new string('x', 1024 * 1024 + 1)
        };

        var format = variant is "syntax" or "alias" ? OpenApiDocumentFormat.Yaml : OpenApiDocumentFormat.Json;
        var result = new OpenApiImporter().Inspect(text, format);

        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.Specification, Is.Null);
        Assert.That(result.Diagnostics.Select(item => item.Code), Does.Contain(code), JsonSerializer.Serialize(result.Diagnostics));
        Assert.That(JsonSerializer.Serialize(result), Does.Not.Contain("secret.example.invalid"));
    }

    [Test]
    public void Inspect_WhenServerContainsSensitiveUrlParts_ReportsRedactedServerAndWarning()
    {
        var text = Fixture("json").Replace("https://api.example.invalid/v1", "https://user:secret@api.example.invalid/v1?token=secret#secret",
            StringComparison.Ordinal);

        var result = new OpenApiImporter().Inspect(text, OpenApiDocumentFormat.Json);

        Assert.That(result.Succeeded, Is.True);
        Assert.That(result.Specification!.Servers, Is.EqualTo(new[] { "https://api.example.invalid/v1" }));
        Assert.That(result.Diagnostics.Any(item => item.Code == "OA_URL_REDACTED" && item.Severity == OpenApiDiagnosticSeverity.Warning), Is.True);
        Assert.That(JsonSerializer.Serialize(result), Does.Not.Contain("secret"));
    }

    [Test]
    public void Inspect_WhenAlreadyCancelled_PropagatesCancellation() =>
        Assert.Throws<OperationCanceledException>(() => new OpenApiImporter().Inspect("{}", OpenApiDocumentFormat.Json,
            new CancellationToken(true)));
}
