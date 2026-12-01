using BolaDetector.Application;
using System.Text.Json;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public class OpenApiInspectionIntegrationTests
{
    [Test]
    public async Task VerificationPlanningRegistration_ProjectsEquivalentCoverageWithoutExecutionServices()
    {
        using var provider = new ServiceCollection().AddOpenApiVerificationPlanning().BuildServiceProvider();
        var inspector = provider.GetRequiredService<IOpenApiInspector>();
        var discovery = provider.GetRequiredService<DiscoverOpenApi>();
        var analyzer = provider.GetRequiredService<AnalyzeOpenApiCoverage>();
        var planner = provider.GetRequiredService<PlanOpenApiVerification>();
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        var (mapping, model) = await provider.GetRequiredService<IOpenApiMappingLoader>()
            .LoadAsync(Path.Combine(configs, "openapi-example-mapping.json"), CancellationToken.None);
        var json = discovery.Execute(await inspector.InspectFileAsync(Path.Combine(configs, "openapi-example.json")));
        var yaml = discovery.Execute(await inspector.InspectFileAsync(Path.Combine(configs, "openapi-example.yaml")));
        var coverage = analyzer.Execute(json, mapping, model);
        var plan = planner.Execute(coverage);
        var invalid = planner.Execute(analyzer.Execute(json, mapping with { Version = 999 }, model));

        Assert.That(JsonSerializer.Serialize(planner.Execute(analyzer.Execute(yaml, mapping, model))), Is.EqualTo(JsonSerializer.Serialize(plan)));
        Assert.That(plan.ExpectedAllowedRepresentedCaseCount, Is.EqualTo(coverage.ExpectedAllowedCaseCount));
        Assert.That(plan.ExpectedDeniedRepresentedCaseCount, Is.EqualTo(coverage.ExpectedDeniedCaseCount));
        Assert.That(coverage.ExpectedDeniedCaseCount, Is.EqualTo(2));
        Assert.That(invalid.Cases, Is.Empty);
        Assert.That(invalid.Diagnostics.Select(item => item.Code), Does.Contain("OM_VERSION"));
        Assert.That(provider.GetService<IScenarioRequestExecutor>(), Is.Null);
        Assert.That(provider.GetService<ITestCredentialProvider>(), Is.Null);
    }

    [Test]
    public async Task CoverageRegistration_ComposesLocalFixturesWithoutExecutionServices()
    {
        using var provider = new ServiceCollection().AddOpenApiCoverageAnalysis().BuildServiceProvider();
        var inspector = provider.GetRequiredService<IOpenApiInspector>();
        var discovery = provider.GetRequiredService<DiscoverOpenApi>();
        var loader = provider.GetRequiredService<IOpenApiMappingLoader>();
        var analyzer = provider.GetRequiredService<AnalyzeOpenApiCoverage>();
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        var (mapping, model) = await loader.LoadAsync(Path.Combine(configs, "openapi-example-mapping.json"), CancellationToken.None);
        var json = discovery.Execute(await inspector.InspectFileAsync(Path.Combine(configs, "openapi-example.json")));
        var yaml = discovery.Execute(await inspector.InspectFileAsync(Path.Combine(configs, "openapi-example.yaml")));
        var result = analyzer.Execute(json, mapping, model);

        Assert.That(result.Succeeded, Is.True);
        Assert.That(JsonSerializer.Serialize(analyzer.Execute(yaml, mapping, model)), Is.EqualTo(JsonSerializer.Serialize(result)));
        Assert.That(provider.GetService<IScenarioRequestExecutor>(), Is.Null);
        Assert.That(provider.GetService<ITestCredentialProvider>(), Is.Null);
        Assert.That(analyzer.Execute(json, mapping with { Version = 999 }, model).Operations, Is.Empty);
    }

    [Test]
    public async Task MappingRegistration_ComposesInspectionDiscoveryAndValidatedLocalConfiguration()
    {
        using var provider = new ServiceCollection().AddOpenApiAuthorizationMapping().BuildServiceProvider();
        var inspector = provider.GetRequiredService<IOpenApiInspector>();
        var discovery = provider.GetRequiredService<DiscoverOpenApi>();
        var loader = provider.GetRequiredService<IOpenApiMappingLoader>();
        var mapper = provider.GetRequiredService<MapOpenApiAuthorization>();
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        var token = CancellationToken.None;
        var (mapping, model) = await loader.LoadAsync(Path.Combine(configs, "openapi-example-mapping.json"), token);

        var json = mapper.Execute(discovery.Execute(await inspector.InspectFileAsync(Path.Combine(configs, "openapi-example.json"))), mapping, model);
        var yaml = mapper.Execute(discovery.Execute(await inspector.InspectFileAsync(Path.Combine(configs, "openapi-example.yaml"))), mapping, model);
        var invalid = mapper.Execute(discovery.Execute(inspector.Inspect(
            """{"openapi":"3.1.0","info":{"title":"Fixture","version":"1"},"paths":{}}""", OpenApiDocumentFormat.Json)), mapping, model);

        Assert.That(json.Succeeded, Is.True);
        Assert.That(json.Operations.Count(item => item.EligibleForScenarioGeneration), Is.EqualTo(1));
        Assert.That(JsonSerializer.Serialize(yaml), Is.EqualTo(JsonSerializer.Serialize(json)));
        Assert.That(JsonSerializer.Serialize(json), Does.Not.Contain("credentialReference").And.Not.Contain("env:"));
        Assert.That(invalid.Diagnostics.Select(item => item.Code), Does.Contain("OA_VERSION").And.Contain("OM_DISCOVERY"));
    }

    [Test]
    public async Task MappingLoader_RejectsDuplicatePropertiesAndUnsafeModelReferences()
    {
        var loader = new JsonOpenApiMappingLoader();
        var file = Path.Combine(Path.GetTempPath(), "bola-map-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await File.WriteAllTextAsync(file, """{"version":1,"VERSION":1,"authorizationModel":"model.json"}""");
            var duplicate = Assert.ThrowsAsync<ConfigurationValidationException>(() => loader.LoadAsync(file, CancellationToken.None));
            Assert.That(duplicate!.Errors.Single().Code, Is.EqualTo("OM_DUPLICATE_PROPERTY"));
            await File.WriteAllTextAsync(file, """{"version":1,"authorizationModel":"../private.json"}""");
            var traversal = Assert.ThrowsAsync<ConfigurationValidationException>(() => loader.LoadAsync(file, CancellationToken.None));
            Assert.That(traversal!.Errors.Single().Code, Is.EqualTo("OM_MODEL_PATH"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    public async Task DiscoveryRegistration_UsesInspectionAndPreservesTheEquivalentFixtureOperations()
    {
        using var provider = new ServiceCollection().AddOpenApiDiscovery().BuildServiceProvider();
        var inspector = provider.GetRequiredService<IOpenApiInspector>();
        var discovery = provider.GetRequiredService<DiscoverOpenApi>();
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var root = Path.Combine(directory!.FullName, "configs");

        var json = discovery.Execute(await inspector.InspectFileAsync(Path.Combine(root, "openapi-example.json")));
        var yaml = discovery.Execute(await inspector.InspectFileAsync(Path.Combine(root, "openapi-example.yaml")));
        var invalid = discovery.Execute(inspector.Inspect("""{"openapi":"3.1.0","info":{"title":"Fixture","version":"1"},"paths":{}}""",
            OpenApiDocumentFormat.Json));

        Assert.That(json.Succeeded, Is.True);
        Assert.That(JsonSerializer.Serialize(yaml), Is.EqualTo(JsonSerializer.Serialize(json)));
        Assert.That(json.Operations.Select(item => item.Key), Is.EqualTo(new[]
        {
            "GET /documents/{documentId}", "HEAD /documents/{documentId}", "POST /documents/{documentId}/attachments"
        }));
        Assert.That(json.Operations[0].IdentifierCandidates.Single().Role, Is.EqualTo(OpenApiIdentifierRole.Target));
        Assert.That(json.Operations[0].Metadata.SecurityMode, Is.EqualTo(OpenApiSecurityMode.Inherited));
        Assert.That(json.Operations[1].Metadata.OperationId, Is.Null);
        Assert.That(json.Operations[1].Metadata.SecurityMode, Is.EqualTo(OpenApiSecurityMode.ExplicitEmpty));
        Assert.That(json.Operations[2].Classification, Is.EqualTo(OpenApiOperationCandidate.Create));
        Assert.That(json.Operations[2].IdentifierCandidates.Single().Role, Is.EqualTo(OpenApiIdentifierRole.Parent));
        Assert.That(json.Relationships.Single().ChildResourceKey, Is.EqualTo("/documents/{documentId}/attachments"));
        Assert.That(invalid.Diagnostics.Select(item => item.Code), Does.Contain("OA_VERSION").And.Contain("OD_INSPECTION_FAILED"));
    }

    [Test]
    public async Task InspectionRegistration_ResolvesBothContractsAndLoadsLocalFixtures()
    {
        using var provider = new ServiceCollection().AddOpenApiInspection().AddBolaDetection().BuildServiceProvider();
        var inspector = provider.GetRequiredService<IOpenApiInspector>();
        Assert.That(provider.GetServices<IOpenApiInspector>().Count(), Is.EqualTo(1));
        Assert.That(provider.GetRequiredService<IOpenApiImporter>(), Is.SameAs(inspector));
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var root = Path.Combine(directory!.FullName, "configs");

        var result = await inspector.InspectFileAsync(Path.Combine(root, "openapi-example.yaml"));
        var missing = await inspector.InspectFileAsync(Path.Combine(root, "unavailable-inspection-fixture.yaml"));
        var format = await inspector.InspectFileAsync(Path.Combine(root, "specification.txt"));
        var remote = await inspector.InspectFileAsync("https://api.example.invalid/specification.yaml");

        Assert.That(result.Succeeded, Is.True);
        Assert.That(missing.Diagnostics.Single().Code, Is.EqualTo("OA_NOT_FOUND"));
        Assert.That(format.Diagnostics.Single().Code, Is.EqualTo("OA_FORMAT"));
        Assert.That(remote.Diagnostics.Single().Code, Is.EqualTo("OA_PATH"));
    }
}
