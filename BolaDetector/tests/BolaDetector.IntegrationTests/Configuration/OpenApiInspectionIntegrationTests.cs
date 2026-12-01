using BolaDetector.Application;
using System.Text.Json;
using System.Text.Json.Nodes;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public class OpenApiInspectionIntegrationTests
{
    [Test]
    public async Task WorkflowRegistration_ComposesLocalStagesAndPreservesPlanIdentityAndParameterOrigins()
    {
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().BuildServiceProvider();
        var workflow = provider.GetRequiredService<ValidateOpenApiWorkflow>();
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        var jsonPath = Path.Combine(configs, "openapi-example.json");
        var yamlPath = Path.Combine(configs, "openapi-example.yaml");
        var mappingPath = Path.Combine(configs, "openapi-example-mapping.json");
        var json = await workflow.ExecuteAsync(jsonPath, mappingPath);
        var yaml = await workflow.ExecuteAsync(yamlPath, mappingPath);
        var inspector = provider.GetRequiredService<IOpenApiInspector>();
        var discovery = provider.GetRequiredService<DiscoverOpenApi>().Execute(await inspector.InspectFileAsync(jsonPath));
        var coverage = await workflow.ExecuteCoverageAsync(discovery, mappingPath);
        var plan = provider.GetRequiredService<PlanOpenApiVerification>().Execute(coverage);

        Assert.That(json.Outcome, Is.EqualTo(OpenApiWorkflowOutcome.Validated));
        Assert.That(json.Stages.Select(item => item.Stage), Is.EqualTo(Enum.GetValues<OpenApiWorkflowStage>()));
        Assert.That(json.Stages.All(item => item.Status == OpenApiStageStatus.Completed), Is.True);
        Assert.That(JsonSerializer.Serialize(yaml), Is.EqualTo(JsonSerializer.Serialize(json)));
        Assert.That(JsonSerializer.Serialize(await workflow.ExecuteAsync(jsonPath, mappingPath)), Is.EqualTo(JsonSerializer.Serialize(json)));
        Assert.That(json.Stages.RemoveAt(0), Has.Length.EqualTo(5));
        Assert.That(json.Stages, Has.Length.EqualTo(6));
        Assert.That(json.Plan!.Cases.Select(item => item.Id), Is.EqualTo(plan.Cases.Select(item => item.Id)));
        Assert.That(json.Diagnostics.Count(item => item.Code == "OD_MISSING_OPERATION_ID"), Is.EqualTo(1));
        Assert.That(json.Consistency!.Succeeded, Is.True);
        var read = json.Consistency.ParameterContracts.Single(item => item.OperationKey.StartsWith("GET ", StringComparison.Ordinal));
        var id = read.Parameters.Single(item => item.Name == "documentId");
        var limit = read.Parameters.Single(item => item.Name == "limit");
        Assert.That(id.Identifier!.Role, Is.EqualTo(OpenApiIdentifierRole.Target));
        Assert.That(id.Schema!.Format, Is.EqualTo("uuid"));
        Assert.That(id.Origin, Is.EqualTo(OpenApiParameterOrigin.PathItem));
        Assert.That(limit.Origin, Is.EqualTo(OpenApiParameterOrigin.Operation));
        Assert.That(limit.Schema!.Format, Is.EqualTo("int64"));
        Assert.That(limit.Support, Is.EqualTo(OpenApiParameterSupport.OptionalOutsideModel));
        var create = json.Consistency.ParameterContracts.Single(item => item.OperationKey.StartsWith("POST ", StringComparison.Ordinal));
        Assert.That(create.Parameters.Single().Identifier!.Role, Is.EqualTo(OpenApiIdentifierRole.Parent));
        Assert.That(create.RequiresBody, Is.True);
        Assert.That(provider.GetService<IScenarioRequestExecutor>(), Is.Null);

        var temporary = Directory.CreateTempSubdirectory("bola-workflow-");
        try
        {
            var excludedPath = Path.Combine(temporary.FullName, "excluded.json");
            var configuration = JsonNode.Parse(await File.ReadAllTextAsync(mappingPath))!;
            configuration["operations"]![0]!["exclusionReason"] = "Fixture excludes Read.";
            await File.WriteAllTextAsync(excludedPath, configuration.ToJsonString());
            File.Copy(Path.Combine(configs, "openapi-authorization-model.json"),
                Path.Combine(temporary.FullName, "openapi-authorization-model.json"));
            var excluded = await workflow.ExecuteAsync(jsonPath, excludedPath);
            Assert.That(excluded.Outcome, Is.EqualTo(OpenApiWorkflowOutcome.Incomplete));
            Assert.That(excluded.Succeeded, Is.True);
            Assert.That(excluded.Plan!.Cases, Is.Empty);
            Assert.That(excluded.Plan.ExcludedOperationCount, Is.EqualTo(3));
            Assert.That(excluded.Plan.MissingContexts, Is.EqualTo(Enum.GetValues<AuthorizationContext>()));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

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
