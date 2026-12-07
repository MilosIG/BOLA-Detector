using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace BolaDetector.EndToEndTests;

[NonParallelizable]
public class LocalRegressionTests
{
    private DirectoryInfo workspace = null!;

    [SetUp]
    public void CreateTemporaryWorkspace() => workspace = Directory.CreateTempSubdirectory("bola-e2e-");

    [TearDown]
    public void RemoveTemporaryWorkspace() => workspace.Delete(recursive: true);

    [Test]
    public async Task Demo_WhenOpenApiFindingIntegrationIsSelected_ReportsOfflineCorrespondence()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--openapi-finding-integration-demo",
                Path.Combine(configs, "openapi-lifecycle-read.yaml"),
                Path.Combine(configs, "multi-identity-read-mapping.json"),
                Path.Combine(configs, "executable-sequence-lifecycle.json")]);

        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        using var report = JsonDocument.Parse(demo.StandardOutput);
        var root = report.RootElement;
        var matching = root.GetProperty("Matching");
        Assert.That(matching.GetProperty("Correspondence").GetString(), Is.EqualTo("Verified"));
        Assert.That(matching.GetProperty("Evidence").GetProperty("Source").GetString(), Is.EqualTo("Synthetic"));
        Assert.That(matching.GetProperty("Evidence").GetProperty("FindingId").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(root.GetProperty("Mismatched").GetProperty("Correspondence").GetString(), Is.EqualTo("Inconsistent"));
        Assert.That(root.GetProperty("Incomplete").GetProperty("Correspondence").GetString(), Is.EqualTo("IncompleteEvidence"));
        Assert.That(root.GetProperty("Logical")[0].GetProperty("Correspondence").GetString(), Is.EqualTo("Unexecuted"));
        Assert.That(demo.StandardOutput, Does.Not.Contain("Synthetic fixture title").And.Not.Contain("env:"));

        var legacyReport = Path.Combine(workspace.FullName, "legacy-report.json");
        await File.WriteAllTextAsync(legacyReport, """
            {"CreatedAt":"2026-01-01T00:00:00Z","Results":[
              {"ScenarioName":"Legacy","TestUser":"alice","ResourceId":"doc","Method":"GET","Path":"/documents/doc",
               "ExpectedAllowed":true,"Response":{"StatusCode":200,"BodyBytes":12},"Verdict":"NoViolationObserved"}]}
            """);
        await using var review = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--openapi-finding-integration-demo",
                "--configured-report",
                Path.Combine(configs, "openapi-lifecycle-read.yaml"),
                Path.Combine(configs, "multi-identity-read-mapping.json"),
                legacyReport]);
        Assert.That(await review.WaitForExitAsync(), Is.Zero, review.Diagnostics);
        using var reviewed = JsonDocument.Parse(review.StandardOutput);
        var legacy = reviewed.RootElement.GetProperty("Assessments")[0];
        Assert.That(legacy.GetProperty("Correspondence").GetString(), Is.EqualTo("Missing"));
        Assert.That(legacy.GetProperty("Evidence").GetProperty("Source").GetString(), Is.EqualTo("Recorded"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Demo_WhenRegressionReductionIsSelected_ExecutesAssertionsOnlyOnRequest(bool validate)
    {
        string[] args = validate
            ? ["--regression-sequence-reduction-demo", "--validate-execution"]
            : ["--regression-sequence-reduction-demo"];
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName, args);

        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        Assert.That(demo.StandardOutput, Does.Contain("Original steps: 8").And.Contain("Reduced steps: 6")
            .And.Contain("Assertion retention: 100%").And.Contain("Candidate evaluations: 2/100"));
        if (validate)
            Assert.That(demo.StandardOutput, Does.Contain("Original executed assertions: 3")
                .And.Contain("Reduced executed assertions: 3").And.Contain("original Passed (Absent), reduced Passed (Absent)")
                .And.Contain("Original cleanup: NotRequired").And.Contain("Reduced cleanup: NotRequired")
                .And.Contain("Functional equivalence: Equivalent"));
        else
            Assert.That(demo.StandardOutput, Does.Contain("This command executes zero assertions.")
                .And.Not.Contain("Functional equivalence:"));
    }

    [Test]
    public async Task Demo_WhenOpenApiInspectionIsSelected_ReportsResultsWithoutContactingTheServer()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var localAddress = $"http://127.0.0.1:{port}";
        var path = Path.Combine(workspace.FullName, "specification.json");
        var specification = """
            {"openapi":"3.0.3","info":{"title":"Process fixture","version":"1"},"servers":[{"url":"SERVER"}],
            "paths":{"/health":{"get":{"responses":{"200":{"description":"OK"}}}}}}
            """.Replace("SERVER", localAddress, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, specification);

        using (var report = await InspectAsync(path, 0))
        {
            Assert.That(report.RootElement.GetProperty("Succeeded").GetBoolean(), Is.True);
            Assert.That(report.RootElement.GetProperty("Specification").GetProperty("Servers")[0].GetString(), Is.EqualTo(localAddress));
        }

        await File.WriteAllTextAsync(path, specification.Replace("\"description\":\"OK\"",
            $"\"$ref\":\"{localAddress}/external.json\"", StringComparison.Ordinal));
        using var failure = await InspectAsync(path, 1);
        Assert.That(failure.RootElement.GetProperty("Succeeded").GetBoolean(), Is.False);
        Assert.That(failure.RootElement.GetProperty("Diagnostics")[0].GetProperty("Code").GetString(), Is.EqualTo("OA_EXTERNAL_REFERENCE"));
        Assert.That(listener.Pending(), Is.False);
    }

    [Test]
    public async Task Demo_WhenOpenApiDiscoveryIsSelected_ReportsCandidatesAndDoesNotContactDeclaredServers()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var path = Path.Combine(workspace.FullName, "discovery.json");
        var fixture = """
            {"openapi":"3.0.3","info":{"title":"Discovery fixture","version":"1"},"servers":[{"url":"SERVER"}],
            "paths":{"/documents/{id}":{"get":{"parameters":[{"name":"id","in":"path","required":true,
            "schema":{"type":"string"}}],"responses":{"200":{"description":"OK"}}}}}}
            """.Replace("SERVER", $"http://127.0.0.1:{port}", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, fixture);

        using var discovered = await InspectAsync(path, 0, "--discover-openapi");
        var report = discovered.RootElement;
        Assert.That(report.GetProperty("Outcome").GetString(), Is.EqualTo("RequiresReview"));
        var operation = report.GetProperty("Operations")[0];
        Assert.That(operation.GetProperty("Key").GetString(), Is.EqualTo("GET /documents/{id}"));
        Assert.That(operation.GetProperty("Classification").GetString(), Is.EqualTo("Read"));
        Assert.That(operation.GetProperty("IdentifierCandidates")[0].GetProperty("Role").GetString(), Is.EqualTo("Target"));
        await File.WriteAllTextAsync(path, fixture.Replace("3.0.3", "3.1.0", StringComparison.Ordinal));
        using var invalid = await InspectAsync(path, 1, "--discover-openapi");
        Assert.That(invalid.RootElement.GetProperty("Outcome").GetString(), Is.EqualTo("Failed"));
        Assert.That(invalid.RootElement.GetProperty("Operations").GetArrayLength(), Is.Zero);
        Assert.That(invalid.RootElement.GetProperty("Diagnostics").EnumerateArray().Select(item => item.GetProperty("Code").GetString()),
            Does.Contain("OA_VERSION").And.Contain("OD_INSPECTION_FAILED"));
        Assert.That(listener.Pending(), Is.False);
    }

    [Test]
    public async Task Demo_WhenOpenApiMappingIsSelected_ReportsExclusionsAndDoesNotContactDeclaredServers()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        var path = Path.Combine(workspace.FullName, "specification.json");
        var fixture = await File.ReadAllTextAsync(Path.Combine(configs, "openapi-example.json"));
        await File.WriteAllTextAsync(path, fixture.Replace("https://api.example.invalid/v1",
            $"http://127.0.0.1:{port}", StringComparison.Ordinal));

        using var mapped = await InspectAsync(path, 0, "--map-openapi", Path.Combine(configs, "openapi-example-mapping.json"));
        var report = mapped.RootElement;
        Assert.That(report.GetProperty("Outcome").GetString(), Is.EqualTo("Valid"));
        Assert.That(report.GetProperty("Operations").EnumerateArray().Count(item => item.GetProperty("Excluded").GetBoolean()), Is.EqualTo(2));
        Assert.That(report.GetProperty("EligibleForScenarioGeneration").GetBoolean(), Is.True);
        var invalidPath = Path.Combine(workspace.FullName, "invalid-mapping.json");
        await File.WriteAllTextAsync(invalidPath, """{"version":999}""");
        using var invalid = await InspectAsync(path, 1, "--map-openapi", invalidPath);
        Assert.That(invalid.RootElement.GetProperty("EligibleForScenarioGeneration").GetBoolean(), Is.False);
        Assert.That(invalid.RootElement.GetProperty("Diagnostics")[0].GetProperty("Code").GetString(), Is.EqualTo("OM_VERSION"));
        Assert.That(listener.Pending(), Is.False);
    }

    [Test]
    public async Task Demo_WhenOpenApiCoverageIsSelected_ReportsOnlyOfflinePolicyCounts()
    {
        const string command = "--analyze-openapi-coverage";
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        var spec = Path.Combine(workspace.FullName, "specification.json");
        var mapping = Path.Combine(workspace.FullName, "mapping.json");
        var model = Path.Combine(workspace.FullName, "openapi-authorization-model.json");
        var fixture = await File.ReadAllTextAsync(Path.Combine(configs, "openapi-example.json"));
        await File.WriteAllTextAsync(spec, fixture.Replace("https://api.example.invalid/v1", address, StringComparison.Ordinal));
        await File.WriteAllTextAsync(mapping, await File.ReadAllTextAsync(Path.Combine(configs, "openapi-example-mapping.json")));
        File.Copy(Path.Combine(configs, "openapi-authorization-model.json"), model);

        using var analyzed = await InspectAsync(spec, 0, command, mapping);
        var report = analyzed.RootElement;
        Assert.That(report.GetProperty("Outcome").GetString(), Is.EqualTo("Analyzed"));
        Assert.That(report.GetProperty("EligibleOperationCount").GetInt32(), Is.EqualTo(1));
        Assert.That(report.GetProperty("ExcludedOperations").EnumerateArray().Select(item => item.GetProperty("OperationKey").GetString()),
            Is.EqualTo(new[] { "HEAD /documents/{documentId}", "POST /documents/{documentId}/attachments" }));
        Assert.That(report.GetProperty("ExpectedAllowedCaseCount").GetInt64(), Is.EqualTo(1));
        Assert.That(report.GetProperty("ExpectedDeniedCaseCount").GetInt64(), Is.EqualTo(2));
        Assert.That(report.GetProperty("MissingContexts").GetArrayLength(), Is.Zero);
        Assert.That(report.GetRawText(), Does.Not.Contain(address).And.Not.Contain("document-fixture").And.Not.Contain("env:"));

        await File.WriteAllTextAsync(model, "{}");
        using var invalidModel = await InspectAsync(spec, 1, command, mapping);
        Assert.That(invalidModel.RootElement.GetProperty("Operations").GetArrayLength(), Is.Zero);
        Assert.That(invalidModel.RootElement.GetProperty("Diagnostics")[0].GetProperty("Location").GetString(), Does.StartWith("authorizationModel."));

        await File.WriteAllTextAsync(mapping, """{"version":999}""");
        using var invalidMapping = await InspectAsync(spec, 1, command, mapping);
        Assert.That(invalidMapping.RootElement.GetProperty("Outcome").GetString(), Is.EqualTo("Failed"));
        Assert.That(invalidMapping.RootElement.GetProperty("Operations").GetArrayLength(), Is.Zero);
        Assert.That(invalidMapping.RootElement.GetProperty("Diagnostics")[0].GetProperty("Code").GetString(), Is.EqualTo("OM_VERSION"));
        Assert.That(listener.Pending(), Is.False);
    }

    [Test]
    public async Task Demo_WhenOpenApiVerificationPlanningIsSelected_ReportsEquivalentOfflinePlans()
    {
        const string command = "--plan-openapi-verification";
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        var mapping = Path.Combine(configs, "openapi-example-mapping.json");
        var jsonPath = Path.Combine(workspace.FullName, "fixture.json");
        var yamlPath = Path.Combine(workspace.FullName, "fixture.yaml");
        foreach (var path in new[] { jsonPath, yamlPath })
        {
            var fixture = await File.ReadAllTextAsync(Path.Combine(configs, "openapi-example" + Path.GetExtension(path)));
            await File.WriteAllTextAsync(path, fixture.Replace("https://api.example.invalid/v1", address, StringComparison.Ordinal));
        }

        using var json = await InspectAsync(jsonPath, 0, command, mapping);
        using var yaml = await InspectAsync(yamlPath, 0, command, mapping);
        var plan = json.RootElement;
        Assert.That(yaml.RootElement.GetRawText(), Is.EqualTo(plan.GetRawText()));
        Assert.That(plan.GetProperty("Outcome").GetString(), Is.EqualTo("Planned"));
        Assert.That(plan.GetProperty("EligibleOperationCount").GetInt32(), Is.EqualTo(1));
        Assert.That(plan.GetProperty("LogicalVerificationCaseCount").GetInt32(), Is.EqualTo(3));
        Assert.That(plan.GetProperty("RepresentedPolicyCaseCount").GetInt64(), Is.EqualTo(3));
        Assert.That(plan.GetProperty("ExpectedAllowedRepresentedCaseCount").GetInt64(), Is.EqualTo(1));
        Assert.That(plan.GetProperty("ExpectedDeniedRepresentedCaseCount").GetInt64(), Is.EqualTo(2));
        Assert.That(plan.GetProperty("ExcludedOperations").EnumerateArray().Select(item => item.GetProperty("OperationKey").GetString()),
            Is.EqualTo(new[] { "HEAD /documents/{documentId}", "POST /documents/{documentId}/attachments" }));
        Assert.That(plan.GetProperty("Cases").EnumerateArray().Select(item => item.GetProperty("Id").GetString()).Distinct().Count(), Is.EqualTo(3));
        Assert.That(plan.GetRawText(), Does.Not.Contain(address).And.Not.Contain("http://").And.Not.Contain("https://")
            .And.Not.Contain("document-fixture").And.Not.Contain("env:").And.Not.Contain("StatusCode").And.Not.Contain("Request"));

        var invalidPath = Path.Combine(workspace.FullName, "invalid-mapping.json");
        await File.WriteAllTextAsync(invalidPath, """{"version":999}""");
        using var invalid = await InspectAsync(jsonPath, 1, command, invalidPath);
        Assert.That(invalid.RootElement.GetProperty("Outcome").GetString(), Is.EqualTo("Failed"));
        Assert.That(invalid.RootElement.GetProperty("Cases").GetArrayLength(), Is.Zero);
        Assert.That(invalid.RootElement.GetProperty("Diagnostics")[0].GetProperty("Code").GetString(), Is.EqualTo("OM_VERSION"));
        Assert.That(listener.Pending(), Is.False);
    }

    [Test]
    public async Task Demo_WhenOpenApiWorkflowIsSelected_ReportsEquivalentStagesAndStopsAtInvalidInputs()
    {
        const string command = "--validate-openapi-workflow";
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        var mapping = Path.Combine(configs, "openapi-example-mapping.json");
        var jsonPath = Path.Combine(workspace.FullName, "workflow.json");
        var yamlPath = Path.Combine(workspace.FullName, "workflow.yaml");
        foreach (var path in new[] { jsonPath, yamlPath })
        {
            var fixture = await File.ReadAllTextAsync(Path.Combine(configs, "openapi-example" + Path.GetExtension(path)));
            await File.WriteAllTextAsync(path, fixture.Replace("https://api.example.invalid/v1", address, StringComparison.Ordinal));
        }

        using var json = await InspectAsync(jsonPath, 0, command, mapping);
        using var yaml = await InspectAsync(yamlPath, 0, command, mapping);
        var report = json.RootElement;
        Assert.That(yaml.RootElement.GetRawText(), Is.EqualTo(report.GetRawText()));
        Assert.That(report.GetProperty("Outcome").GetString(), Is.EqualTo("Validated"));
        Assert.That(Statuses(report), Is.EqualTo(Enumerable.Repeat("Completed", 6)));
        Assert.That(report.GetProperty("Discovery").GetProperty("OperationCount").GetInt32(), Is.EqualTo(3));
        Assert.That(report.GetProperty("Plan").GetProperty("RepresentedPolicyCaseCount").GetInt64(), Is.EqualTo(3));
        Assert.That(report.GetProperty("Plan").GetProperty("ExcludedOperationCount").GetInt32(), Is.EqualTo(2));
        Assert.That(report.GetProperty("Limitations").GetArrayLength(), Is.GreaterThan(0));
        Assert.That(report.GetRawText(), Does.Not.Contain(address).And.Not.Contain("env:").And.Not.Contain("document-fixture"));

        var invalidMapping = Path.Combine(workspace.FullName, "invalid.json");
        await File.WriteAllTextAsync(invalidMapping, """{"version":999}""");
        using var badMap = await InspectAsync(jsonPath, 1, command, invalidMapping);
        Assert.That(Statuses(badMap.RootElement), Is.EqualTo(new[] { "Completed", "Completed", "Failed", "NotExecuted", "NotExecuted", "NotExecuted" }));
        Assert.That(badMap.RootElement.GetProperty("Plan").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(Codes(badMap.RootElement), Does.Contain("OM_VERSION"));

        await File.WriteAllTextAsync(jsonPath, """{"openapi":"3.1.0","info":{"title":"Fixture","version":"1"},"paths":{}}""");
        using var badSpec = await InspectAsync(jsonPath, 1, command, mapping);
        Assert.That(Statuses(badSpec.RootElement), Is.EqualTo(new[] { "Failed" }.Concat(Enumerable.Repeat("NotExecuted", 5))));
        Assert.That(badSpec.RootElement.GetProperty("Plan").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(Codes(badSpec.RootElement), Is.EqualTo(new[] { "OA_VERSION" }));
        Assert.That(listener.Pending(), Is.False);

        static IEnumerable<string?> Statuses(JsonElement root) =>
            root.GetProperty("Stages").EnumerateArray().Select(item => item.GetProperty("Status").GetString());
        static IEnumerable<string?> Codes(JsonElement root) =>
            root.GetProperty("Diagnostics").EnumerateArray().Select(item => item.GetProperty("Code").GetString());
    }

    [Test]
    public async Task Demo_WhenArtifactModelingIsSelected_PrintsStableSanitizedEvidence()
    {
        var first = await RunArtifactDemoAsync();
        Assert.That(await RunArtifactDemoAsync(), Is.EqualTo(first));
        using var report = JsonDocument.Parse(first);
        var artifacts = report.RootElement.GetProperty("Results").EnumerateArray()
            .Select(result => result.GetProperty("Artifact")).ToArray();
        Assert.That(artifacts.Select(item => item.GetProperty("Operation").GetString()), Is.EqualTo(new[] { "Read", "Write", "Delete", "Delete" }));
        Assert.That(artifacts.Select(item => item.GetProperty("Source").GetString()), Is.EqualTo(new[] { "Synthetic", "Synthetic", "Recorded", "Synthetic" }));
        Assert.That(artifacts.Select(item => item.GetProperty("Evidence").GetProperty("Category").GetString()),
            Is.EqualTo(new[] { "Read", "Write", "Delete", "Delete" }));
        Assert.That(artifacts.All(item => !item.GetProperty("HasSequence").GetBoolean()), Is.True);
        Assert.That(artifacts[2].GetProperty("Evidence").GetProperty("ResultingState").GetString(), Is.EqualTo("VerifiedAbsent"));
        Assert.That(artifacts[3].GetProperty("Limitations").EnumerateArray().Select(item => item.GetString()),
            Does.Contain("ObservationWindowIncomplete"));
        Assert.That(report.RootElement.GetProperty("UnsupportedVersion").GetProperty("Diagnostics")[0].GetProperty("Code").GetString(),
            Is.EqualTo("RA_VERSION"));
        Assert.That(first, Does.Not.Contain("attachment-example").And.Not.Contain("doc-example").And.Not.Contain("/documents")
            .And.Not.Contain("ActorId").And.Not.Contain("Credential").And.Not.Contain("SanitizedRequests"));

        async Task<string> RunArtifactDemoAsync()
        {
            await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName, ["--replay-artifact-demo"]);
            Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
            Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
            return demo.StandardOutput;
        }
    }

    [Test]
    public async Task Demo_WhenArtifactPersistenceIsSelected_RoundTripsFixturesAndRejectsInvalidFiles()
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName, ["--replay-artifact-persistence-demo"]);
        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        using var output = JsonDocument.Parse(demo.StandardOutput);
        var roundTrips = output.RootElement.GetProperty("RoundTrips").EnumerateArray().ToDictionary(item => item.GetProperty("Assessment").GetString()!);
        Assert.That(roundTrips, Has.Count.EqualTo(6));
        Assert.That(roundTrips.Values.All(item => item.GetProperty("Preserved").GetBoolean() && item.GetProperty("Deterministic").GetBoolean()), Is.True);
        Assert.That(roundTrips["synthetic-confirmed"].GetProperty("Verdict").GetString(), Is.EqualTo("ConfirmedViolation"));
        Assert.That(roundTrips["synthetic-confirmed"].GetProperty("Source").GetString(), Is.EqualTo("Synthetic"));
        Assert.That(roundTrips["delete-missing-baseline"].GetProperty("Verdict").GetString(), Is.EqualTo("LimitedVerification"));
        Assert.That(roundTrips["prepared-lifecycle"].GetProperty("HasSequence").GetBoolean(), Is.True);
        var rejections = output.RootElement.GetProperty("Rejections").EnumerateArray().ToArray();
        Assert.That(rejections.All(item => item.GetProperty("RejectedAsExpected").GetBoolean()), Is.True);
        Assert.That(rejections.Select(item => item.GetProperty("DiagnosticCodes")[0].GetString()),
            Is.EqualTo(new[] { "RA_VERSION", "RA_ID", "RA_JSON" }));
    }

    [Test]
    public async Task Demo_WhenReplayEngineIsSelected_ReanalyzesPreparedEvidenceDeterministically()
    {
        var first = await AnalyzeAsync();
        Assert.That(await AnalyzeAsync(), Is.EqualTo(first));
        using var output = JsonDocument.Parse(first);
        var report = output.RootElement;
        var cases = report.GetProperty("Results").EnumerateArray()
            .ToDictionary(item => item.GetProperty("Artifact").GetProperty("AssessmentId").GetString()!);
        Assert.That(cases, Has.Count.EqualTo(7));
        Assert.That(cases["synthetic-read"].GetProperty("CalculatedVerdict").GetString(), Is.EqualTo("NoViolationObserved"));
        Assert.That(cases["permitted-write"].GetProperty("CalculatedVerdict").GetString(), Is.EqualTo("NoViolationObserved"));
        Assert.That(cases["permitted-delete"].GetProperty("CalculatedVerdict").GetString(), Is.EqualTo("NoViolationObserved"));
        Assert.That(cases["delete-missing-baseline"].GetProperty("CalculatedVerdict").GetString(), Is.EqualTo("LimitedVerification"));
        Assert.That(cases["synthetic-confirmed"].GetProperty("CalculatedVerdict").GetString(), Is.EqualTo("ConfirmedViolation"));
        Assert.That(cases["legacy-read"].GetProperty("Outcome").GetString(), Is.EqualTo("Unavailable"));
        Assert.That(cases["legacy-read"].GetProperty("CalculatedVerdict").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(report.GetProperty("PersistedEquivalent").GetBoolean(), Is.True);
        var recorded = cases["prepared-lifecycle"].GetProperty("Artifact").GetProperty("Sequence");
        Assert.That(recorded.GetProperty("Steps").GetArrayLength(), Is.EqualTo(3));
        var persisted = report.GetProperty("Persisted").GetProperty("Artifact").GetProperty("Sequence");
        Assert.That(JsonNode.DeepEquals(JsonNode.Parse(persisted.GetRawText()), JsonNode.Parse(recorded.GetRawText())), Is.True);
        Assert.That(report.GetProperty("Invalid").GetProperty("Diagnostics")[0].GetProperty("Code").GetString(), Is.EqualTo("RA_ID"));
        Assert.That(first, Does.Not.Contain("fixture-user").And.Not.Contain("/documents/fixture-id"));

        async Task<string> AnalyzeAsync()
        {
            await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName, ["--replay-engine-demo"]);
            Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
            Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
            return demo.StandardOutput;
        }
    }

    [Test]
    public async Task Demo_WhenReplayComparisonIsSelected_ReportsOfflineConsistencyAndIntentionalMismatch()
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName, ["--replay-comparison-demo"]);
        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        using var output = JsonDocument.Parse(demo.StandardOutput);
        var root = output.RootElement;
        var batch = root.GetProperty("Batch");
        var summary = batch.GetProperty("Summary");
        Assert.That(summary.GetProperty("TotalSubmittedEntryCount").GetInt32(), Is.EqualTo(9));
        Assert.That(summary.GetProperty("MatchCount").GetInt32(), Is.EqualTo(6));
        Assert.That(summary.GetProperty("VerdictAgreementRate").GetDecimal(), Is.EqualTo(0.857143m));
        Assert.That(summary.GetProperty("ReanalysisCoverage").GetDecimal(), Is.EqualTo(0.875m));
        Assert.That(summary.GetProperty("OverallMatchingProportion").GetDecimal(), Is.EqualTo(0.666667m));
        var entries = batch.GetProperty("Entries").EnumerateArray().ToArray();
        var mismatch = entries.Single(entry => entry.GetProperty("Outcome").GetString() == "Mismatch");
        Assert.That(mismatch.GetProperty("OriginalVerdict").GetString(), Is.EqualTo("ConfirmedViolation"));
        Assert.That(mismatch.GetProperty("CalculatedVerdict").GetString(), Is.EqualTo("NoViolationObserved"));
        Assert.That(mismatch.GetProperty("Artifact").GetProperty("Source").GetString(), Is.EqualTo("Synthetic"));
        Assert.That(batch.GetProperty("TransitionMatrix").GetProperty("Rows")[2].GetProperty("Counts")[0].GetInt32(), Is.EqualTo(1));
        Assert.That(batch.GetProperty("BySource").EnumerateArray().Select(item => item.GetProperty("Source").GetString()),
            Is.EqualTo(new[] { "Synthetic", "Recorded", "AuthorizedInMemoryLifecycle" }));
        Assert.That(entries[^1].GetProperty("Diagnostics")[0].GetProperty("Code").GetString(), Is.EqualTo("RA_ID"));
        Assert.That(root.GetProperty("Persisted").GetProperty("Artifact").GetProperty("Sequence").GetProperty("Steps").GetArrayLength(), Is.EqualTo(3));
        Assert.That(root.GetProperty("Deterministic").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("PersistedEquivalent").GetBoolean(), Is.True);
    }

    [Test]
    public async Task Demo_WhenReplayWorkflowIsSelected_ReportsStagesAndEquivalentOfflineResults()
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName, ["--replay-workflow-demo"]);
        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        using var document = JsonDocument.Parse(demo.StandardOutput);
        var root = document.RootElement;
        var batch = root.GetProperty("Batch");
        Assert.That(batch.GetProperty("Outcome").GetString(), Is.EqualTo("Incomplete"));
        Assert.That(batch.GetProperty("ConsistencyDiagnostics").GetArrayLength(), Is.Zero);
        Assert.That(batch.GetProperty("Entries").GetArrayLength(), Is.EqualTo(9));
        var stages = root.GetProperty("RoundTrip").GetProperty("Entries")[0].GetProperty("Stages");
        Assert.That(stages.EnumerateArray().Select(item => item.GetProperty("Status").GetString()), Is.All.EqualTo("Completed"));
        var failures = root.GetProperty("FailureCases").GetProperty("Comparison").GetProperty("Entries");
        Assert.That(failures[0].GetProperty("Diagnostics")[0].GetProperty("Code").GetString(), Is.EqualTo("RA_JSON"));
        Assert.That(failures[1].GetProperty("Diagnostics")[0].GetProperty("Code").GetString(), Is.EqualTo("RA_VERSION"));
        Assert.That(root.GetProperty("ExpectedFailures").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("Deterministic").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("PersistedEquivalent").GetBoolean(), Is.True);
    }

    [Test]
    public async Task Demo_WhenLifecycleReadIsSelected_VerifiesDynamicDocumentAndCleansUpBothResources()
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName, 5081);
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--openapi-lifecycle-read-demo",
                Path.Combine(configs, "openapi-lifecycle-read.yaml"),
                Path.Combine(configs, "openapi-lifecycle-read-mapping.json")],
            new Dictionary<string, string> { ["ALICE_TEST_USER"] = "alice" });

        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        using var parsed = JsonDocument.Parse(demo.StandardOutput);
        var report = parsed.RootElement;
        Assert.That(report.GetProperty("Outcome").GetString(), Is.EqualTo("Verified"));
        Assert.That(report.GetProperty("Evidence").GetProperty("ProtectedDataMatched").GetBoolean(), Is.True);
        Assert.That(report.GetProperty("Lifecycle").GetProperty("HasUnresolvedCleanup").GetBoolean(), Is.False);
        var bindings = report.GetProperty("Resources");
        Assert.That(bindings.GetArrayLength(), Is.EqualTo(2));
        var document = bindings[0].GetProperty("Identity").GetProperty("Id").GetGuid();
        var attachment = bindings[1].GetProperty("Identity").GetProperty("Id").GetGuid();
        Assert.That(bindings[1].GetProperty("Parent").GetProperty("Id").GetGuid(), Is.EqualTo(document));
        Assert.That(report.GetProperty("ReadBinding").GetProperty("Resource").GetProperty("Id").GetString(),
            Is.EqualTo(document.ToString("N")));
        api.Client.DefaultRequestHeaders.Add("X-Test-User", "alice");
        using var absentDocument = await api.Client.GetAsync($"/documents/{document:N}");
        using var absentAttachment = await api.Client.GetAsync($"/documents/attachments/{attachment:N}");
        Assert.That(absentDocument.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(absentAttachment.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Demo_WhenMultiIdentitySequenceIsSelected_SeparatesRuntimeEvidenceAndLogicalDecisions(bool mutations)
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName, 5081);
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            [mutations ? "--runtime-evidence-integration-demo" : "--multi-identity-sequence-demo",
                Path.Combine(configs, "openapi-lifecycle-read.yaml"),
                Path.Combine(configs, "multi-identity-read-mapping.json"),
                Path.Combine(configs, mutations ? "runtime-evidence-sequence.json" : "multi-identity-read-sequence.json")],
            new Dictionary<string, string> { ["ALICE_TEST_USER"] = "alice", ["BOB_TEST_USER"] = "bob" });

        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        using var parsed = JsonDocument.Parse(demo.StandardOutput);
        var report = parsed.RootElement;
        Assert.That(report.GetProperty("Outcome").GetString(), Is.EqualTo("Verified"));
        var lifecycle = report.GetProperty("Lifecycle");
        Assert.That(lifecycle.GetProperty("HasUnresolvedCleanup").GetBoolean(), Is.False);
        var steps = report.GetProperty("Steps").EnumerateArray().ToArray();
        var executed = mutations ? 4 : 2;
        Assert.That(steps, Has.Length.EqualTo(executed + 2));
        Assert.That(steps.Take(executed).Select(step => step.GetProperty("Outcome").GetString()), Is.All.EqualTo("Verified"));
        Assert.That(steps.Skip(executed).Select(step => step.GetProperty("Outcome").GetString()), Is.All.EqualTo("PolicyEvaluated"));
        Assert.That(steps.Select(step => step.GetProperty("ExpectedAllowed").GetBoolean()),
            Is.EqualTo(Enumerable.Repeat(true, executed).Concat(new[] { false, false })));
        Assert.That(steps.Take(2).Select(step => step.GetProperty("Evidence").GetProperty("ProtectedDataMatched").GetBoolean()), Is.All.True);
        Assert.That(steps.Skip(2).Select(step => step.GetProperty("Observation").ValueKind), Is.All.EqualTo(JsonValueKind.Null));
        Assert.That(steps.Skip(executed).Select(step => step.GetProperty("RuntimeEvidence").ValueKind), Is.All.EqualTo(JsonValueKind.Null));
        if (mutations)
        {
            var assessments = report.GetProperty("RuntimeAnalysis").GetProperty("Assessments");
            Assert.That(assessments.GetArrayLength(), Is.EqualTo(4));
            Assert.That(assessments[2].GetProperty("Write").GetProperty("StateEvidence").GetString(), Is.EqualTo("IntendedChange"));
            var deletion = assessments[3].GetProperty("Delete");
            Assert.That(deletion.GetProperty("StateEvidence").GetString(), Is.EqualTo("VerifiedAbsence"));
            Assert.That(deletion.GetProperty("ResultingState").GetString(), Is.EqualTo("VerifiedAbsent"));
        }
        var bindings = report.GetProperty("Bindings").EnumerateArray().ToArray();
        Assert.That(bindings.Select(binding => binding.GetProperty("Owner").GetString()), Is.EqualTo(new[] { "alice", "alice", "bob" }));
        Assert.That(bindings.Select(binding => binding.GetProperty("ExecutionId").GetGuid()), Is.All.EqualTo(lifecycle.GetProperty("ExecutionId").GetGuid()));
        foreach (var binding in bindings)
        {
            var identity = binding.GetProperty("Identity");
            var id = identity.GetProperty("Id").GetGuid();
            var path = identity.GetProperty("Type").GetString() == "Attachment" ? $"/documents/attachments/{id:N}" : $"/documents/{id:N}";
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Test-User", binding.GetProperty("Owner").GetString());
            using var response = await api.Client.SendAsync(request);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }

    [Test]
    public async Task Demo_WhenFindingReproductionIsSelected_RepeatsOwnerEvidenceWithFreshResources()
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName, 5081);
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--finding-reproduction-demo",
                Path.Combine(configs, "openapi-lifecycle-read.yaml"),
                Path.Combine(configs, "multi-identity-read-mapping.json"),
                Path.Combine(configs, "runtime-evidence-sequence.json")],
            new Dictionary<string, string> { ["ALICE_TEST_USER"] = "alice", ["BOB_TEST_USER"] = "bob" });

        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        using var json = JsonDocument.Parse(demo.StandardOutput);
        var report = json.RootElement;
        var original = report.GetProperty("Original");
        var reproduction = report.GetProperty("Reproduction");
        var fresh = reproduction.GetProperty("Fresh");
        Assert.That(reproduction.GetProperty("Outcome").GetString(), Is.EqualTo("ReproducedAuthorizedBehavior"));
        Assert.That(report.GetProperty("Outcome").GetString(), Is.EqualTo("ReproducedAuthorizedBehavior"));
        var validation = report.GetProperty("Validation");
        Assert.That(validation.GetProperty("OriginalTraceComplete").GetBoolean(), Is.True);
        Assert.That(validation.GetProperty("FreshTraceComplete").GetBoolean(), Is.True);
        Assert.That(validation.GetProperty("FreshBindingsIndependent").GetBoolean(), Is.True);
        Assert.That(original.GetProperty("Workflow").GetProperty("Stages").EnumerateArray()
            .Select(stage => stage.GetProperty("Status").GetString()), Is.All.EqualTo("Completed"));
        Assert.That(reproduction.GetProperty("Workflow").GetProperty("Outcome").GetString(), Is.EqualTo("Validated"));
        Assert.That(report.GetProperty("NegativeCase").GetProperty("Rejection").GetString(), Is.EqualTo("Unsupported"));
        Assert.That(original.GetProperty("ExecutionId").GetGuid(), Is.Not.EqualTo(fresh.GetProperty("ExecutionId").GetGuid()));
        Assert.That(report.GetProperty("OriginalCleanup").GetProperty("HasUnresolvedCleanup").GetBoolean(), Is.False);
        Assert.That(reproduction.GetProperty("Cleanup").GetProperty("HasUnresolvedCleanup").GetBoolean(), Is.False);
        var originalSteps = original.GetProperty("Steps").EnumerateArray().ToArray();
        var freshSteps = fresh.GetProperty("Steps").EnumerateArray().ToArray();
        Assert.That(freshSteps.Select(step => step.GetProperty("LogicalId").GetString()),
            Is.EqualTo(originalSteps.Select(step => step.GetProperty("LogicalId").GetString())));
        Assert.That(freshSteps.Take(4).Select(step => step.GetProperty("EvidenceStatus").GetString()), Is.All.EqualTo("Complete"));
        Assert.That(freshSteps.Skip(4).Select(step => step.GetProperty("Evidence").ValueKind), Is.All.EqualTo(JsonValueKind.Null));
        var ids = new HashSet<Guid>();
        foreach (var binding in original.GetProperty("Bindings").EnumerateArray().Concat(fresh.GetProperty("Bindings").EnumerateArray()))
        {
            var identity = binding.GetProperty("Identity");
            var id = identity.GetProperty("Id").GetGuid();
            Assert.That(ids.Add(id), Is.True);
            var path = identity.GetProperty("Type").GetString() == "Attachment" ? $"/documents/attachments/{id:N}" : $"/documents/{id:N}";
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Test-User", binding.GetProperty("Owner").GetString());
            using var response = await api.Client.SendAsync(request);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
        Assert.That(ids, Has.Count.EqualTo(6));
    }

    [TestCase("--generate-executable-sequence-demo")]
    [TestCase("--controlled-authorization-verification-demo")]
    [TestCase("--runtime-state-change-verification-demo")]
    public async Task Demo_WhenGenerationIsSelected_ExecutesOwnerStepsFromLifecycleInputs(string command)
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName, 5081);
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        var lifecyclePath = Path.Combine(configs, "executable-sequence-lifecycle.json");
        using var input = JsonDocument.Parse(await File.ReadAllTextAsync(lifecyclePath));
        Assert.That(input.RootElement.TryGetProperty("steps", out _), Is.False);
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            [command,
                Path.Combine(configs, "openapi-lifecycle-read.yaml"),
                Path.Combine(configs, "multi-identity-read-mapping.json"),
                lifecyclePath],
            new Dictionary<string, string> { ["ALICE_TEST_USER"] = "alice", ["BOB_TEST_USER"] = "bob" });

        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        using var parsed = JsonDocument.Parse(demo.StandardOutput);
        var generation = parsed.RootElement.GetProperty("Generation");
        var execution = parsed.RootElement.GetProperty("Execution");
        Assert.That(generation.GetProperty("Outcome").GetString(), Is.EqualTo("Generated"));
        Assert.That(execution.GetProperty("Outcome").GetString(), Is.EqualTo("Verified"));
        if (command == "--controlled-authorization-verification-demo")
        {
            var cases = parsed.RootElement.GetProperty("Verification").EnumerateArray().ToArray();
            Assert.That(cases.Select(item => item.GetProperty("Outcome").GetString()), Is.EqualTo(new[]
                { "Authorized", "Authorized", "Unexecuted", "Unexecuted" }));
            Assert.That(cases.Take(2).Select(item => item.GetProperty("Source").GetString()), Is.All.EqualTo("OwnerRuntime"));
            Assert.That(cases.Skip(2).Select(item => item.GetProperty("Verdict").ValueKind), Is.All.EqualTo(JsonValueKind.Null));
        }
        if (command == "--runtime-state-change-verification-demo")
        {
            var cases = parsed.RootElement.GetProperty("Verification").EnumerateArray().ToArray();
            Assert.That(cases.Select(item => item.GetProperty("OperationType").GetString()),
                Is.EqualTo(new[] { "Read", "Read", "Write", "Delete", "Read", "Read" }));
            Assert.That(cases.Take(4).Select(item => item.GetProperty("Outcome").GetString()), Is.All.EqualTo("Authorized"));
            Assert.That(cases.Take(4).Select(item => item.GetProperty("EvidenceStatus").GetString()), Is.All.EqualTo("Complete"));
            Assert.That(cases[2].GetProperty("Write").GetProperty("StateEvidence").GetString(), Is.EqualTo("IntendedChange"));
            Assert.That(cases[3].GetProperty("Delete").GetProperty("StateEvidence").GetString(), Is.EqualTo("VerifiedAbsence"));
            foreach (var mutation in cases.Skip(2).Take(2))
            {
                Assert.That(mutation.GetProperty("Operation").ValueKind, Is.EqualTo(JsonValueKind.Null));
                Assert.That(mutation.GetProperty("OccurrenceId").GetString(), Is.Not.Empty);
                var window = mutation.GetProperty("MutationOrders");
                var operation = window.GetProperty("Operation").GetInt32();
                Assert.That(window.GetProperty("Before").GetInt32(), Is.EqualTo(operation - 1));
                Assert.That(window.GetProperty("After").GetInt32(), Is.EqualTo(operation + 1));
                Assert.That(mutation.GetProperty("StateChangeCoverage").GetString(), Is.EqualTo("CompleteAuthorizedRuntime"));
                Assert.That(mutation.GetProperty("Cleanup").GetString(), Is.EqualTo("Completed"));
                var observations = mutation.GetProperty("MutationObservations");
                Assert.That(observations.GetProperty("Operation").GetProperty("Outcome").GetString(), Is.EqualTo("Acknowledged"));
                Assert.That(observations.GetProperty("After").GetProperty("Order").GetInt32(), Is.EqualTo(operation + 1));
            }
            Assert.That(parsed.RootElement.GetProperty("StateChangeCoverage").GetArrayLength(), Is.EqualTo(2));
            Assert.That(cases.Skip(4).Select(item => item.GetProperty("Verdict").ValueKind), Is.All.EqualTo(JsonValueKind.Null));
        }
        Assert.That(parsed.RootElement.GetProperty("Trace").GetProperty("Complete").GetBoolean(), Is.True);
        Assert.That(generation.GetProperty("LogicalOnlyCases").EnumerateArray()
            .Select(item => item.GetProperty("ExpectedAllowed").GetBoolean()), Is.All.False);
        var steps = generation.GetProperty("Steps").EnumerateArray().ToArray();
        Assert.That(steps.Select(step => step.GetProperty("Origin").GetString()), Is.EqualTo(new[]
            { "OpenApiRead", "OpenApiRead", "ExplicitAttachmentIntent", "ExplicitAttachmentIntent" }));
        Assert.That(execution.GetProperty("Steps").EnumerateArray().Select(step => step.GetProperty("Step").GetProperty("Id").GetString()),
            Is.EqualTo(steps.Select(step => step.GetProperty("StepId").GetString())));
        var bindings = execution.GetProperty("Bindings").EnumerateArray().ToArray();
        Assert.That(bindings, Has.Length.EqualTo(3));
        Assert.That(execution.GetProperty("Lifecycle").GetProperty("HasUnresolvedCleanup").GetBoolean(), Is.False);
        foreach (var binding in bindings)
        {
            var identity = binding.GetProperty("Identity");
            var id = identity.GetProperty("Id").GetGuid();
            var prefix = identity.GetProperty("Type").GetString() == "Attachment" ? "/documents/attachments/" : "/documents/";
            using var request = new HttpRequestMessage(HttpMethod.Get, prefix + id.ToString("N"));
            request.Headers.Add("X-Test-User", binding.GetProperty("Owner").GetString());
            using var response = await api.Client.SendAsync(request);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }

    [Test]
    public async Task Demo_RedactsCaptureAndRejectsModifiedArtifactOffline()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        var spec = Path.Combine(configs, "openapi-lifecycle-read.yaml");
        var mapping = Path.Combine(configs, "multi-identity-read-mapping.json");
        var lifecycle = Path.Combine(configs, "executable-sequence-lifecycle.json");
        using var workflow = await InspectAsync(spec, 0, "--validate-openapi-workflow", mapping);
        var policy = workflow.RootElement.GetProperty("Plan").GetProperty("Cases").EnumerateArray()
            .Single(item => item.GetProperty("Context").GetString() == "SameOrganizationNonOwner");
        var caseId = policy.GetProperty("Id").GetString();
        var operationKey = policy.GetProperty("OperationKey").GetString();
        var ownerOrg = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var id = Guid.NewGuid().ToString("N");
        var executionId = Guid.NewGuid();
        var body = JsonSerializer.Serialize(new { id, title = "private-protected-value", token = "private-response-token" });
        var capturePath = Path.Combine(workspace.FullName, "capture.json");
        var producerPath = Path.Combine(workspace.FullName, "producer.json");
        var artifactPath = Path.Combine(workspace.FullName, "redacted.json");
        await File.WriteAllTextAsync(capturePath, JsonSerializer.Serialize(new
        {
            caseId,
            logicalResource = "alice-document",
            source = "Synthetic",
            observations = new[] { Observation("alice", 200, body, 1), Observation("bob", 403, "", 2) }
        }));
        await File.WriteAllTextAsync(producerPath, """
            {"producer":{"sourceId":"local-case","producer":"test-harness","producerVersion":"1"},"secrets":["private-response-token"]}
            """);

        using var exported = await VerifyAsync(capturePath, 0, "--redact-to", artifactPath, producerPath);
        var artifactText = await File.ReadAllTextAsync(artifactPath);
        using var reviewed = await VerifyAsync(artifactPath, 0, "--review-redacted");
        foreach (var result in new[] { exported, reviewed })
        {
            var verification = result.RootElement.GetProperty("CapturedVerification");
            Assert.That(verification.GetProperty("Outcome").GetString(), Is.EqualTo("Enforced"));
            Assert.That(verification.GetProperty("EvidenceStatus").GetString(), Is.EqualTo("Complete"));
            Assert.That(verification.GetProperty("ExecutionId").GetGuid(), Is.EqualTo(executionId));
            Assert.That(result.RootElement.GetProperty("RedactedCapture").GetProperty("Sha256").GetString(), Has.Length.EqualTo(64));
        }
        foreach (var text in new[] { artifactText, exported.RootElement.GetRawText(), reviewed.RootElement.GetRawText() })
            Assert.That(text, Does.Not.Contain("private-protected-value").And.Not.Contain("private-response-token")
                .And.Not.Contain("private-header-value").And.Not.Contain("private-cookie-value"));

        var changed = JsonNode.Parse(artifactText)!;
        changed["payload"]!["producer"]!["producer"] = "modified-producer";
        await File.WriteAllTextAsync(artifactPath, changed.ToJsonString());
        using var rejected = await VerifyAsync(artifactPath, 1, "--review-redacted");
        Assert.That(rejected.RootElement.GetProperty("Diagnostic").GetProperty("Code").GetString(), Is.EqualTo("CV_ARTIFACT"));

        object Observation(string actor, int status, string content, int order) => new
        {
            method = "GET",
            operationKey,
            owner = "alice",
            organizationId = ownerOrg,
            actorOrganizationId = ownerOrg,
            order,
            observation = new
            {
                executionId,
                actor,
                resourceId = id,
                response = new
                {
                    path = "/documents/" + id,
                    body = content,
                    headers = new { Authorization = "private-header-value", Cookie = "private-cookie-value" },
                    observation = new { statusCode = status, bodyBytes = content.Length }
                }
            }
        };

        async Task<JsonDocument> VerifyAsync(string input, int expectedExit, params string[] options)
        {
            await using var process = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
                ["--controlled-authorization-verification-demo", spec, mapping, lifecycle, input, .. options]);
            Assert.That(await process.WaitForExitAsync(), Is.EqualTo(expectedExit), process.Diagnostics);
            return JsonDocument.Parse(process.StandardOutput);
        }
    }

    private async Task<JsonDocument> InspectAsync(string path, int exitCode, string command = "--inspect-openapi",
        params string[] additionalArguments)
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            [command, path, .. additionalArguments]);
        Assert.That(await demo.WaitForExitAsync(), Is.EqualTo(exitCode), demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        return JsonDocument.Parse(demo.StandardOutput);
    }

    [Test]
    public async Task Demo_WhenEvaluationIsSelected_ReportsDeterministicSyntheticAndAuthorizedMetrics()
    {
        var first = await RunEvaluationAsync();
        Assert.That(await RunEvaluationAsync(), Is.EqualTo(first));
        using var document = JsonDocument.Parse(first);
        var report = document.RootElement;
        Assert.That(report.GetProperty("DatasetId").GetString(), Is.EqualTo("bola-evidence"));
        Assert.That(report.GetProperty("DatasetVersion").GetInt32(), Is.EqualTo(1));
        Assert.That(report.GetProperty("Limitation").GetString(), Does.Contain("live vulnerability discovery"));
        AssertEvaluationTotals(report, 35);

        using var lifecycle = JsonDocument.Parse(await RunEvaluationAsync("--authorized-lifecycle"));
        AssertEvaluationTotals(lifecycle.RootElement, 38);
        var cases = lifecycle.RootElement.GetProperty("Cases").EnumerateArray().ToArray();
        Assert.That(cases.Count(item => item.GetProperty("Source").GetString() == "AuthorizedInMemoryLifecycle"), Is.EqualTo(3));
        Assert.That(cases.Last().GetProperty("Actual").GetProperty("Finding").GetProperty("Verdict").GetString(), Is.EqualTo("LimitedVerification"));
        await using var invalid = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--evaluate-detection", "--invalid"]);
        Assert.That(await invalid.WaitForExitAsync(), Is.EqualTo(1), invalid.Diagnostics);
        Assert.That(invalid.StandardOutput, Is.Empty);
        Assert.That(Directory.EnumerateFileSystemEntries(workspace.FullName), Is.Empty);
    }

    [Test]
    public async Task Demo_WhenHttpEvaluationIsSelected_KeepsHttpAndInMemoryEvidenceSeparate()
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName, 5081);
        using var document = JsonDocument.Parse(await RunEvaluationAsync("--authorized-http-lifecycle"));
        var report = document.RootElement;
        AssertEvaluationTotals(report, 40);
        var cases = report.GetProperty("Cases").EnumerateArray().ToArray();
        var http = cases.Where(item => item.GetProperty("Source").GetString() == "AuthorizedHttpLifecycle").ToArray();
        Assert.That(http.Select(item => item.GetProperty("Operation").GetString()), Is.EqualTo(new[] { "Write", "Delete" }));
        Assert.That(cases.Count(item => item.GetProperty("Source").GetString() == "AuthorizedInMemoryLifecycle"), Is.EqualTo(3));
        var actual = http[1].GetProperty("Actual");
        Assert.That(actual.GetProperty("Delete").GetProperty("ResultingState").GetString(), Is.EqualTo("VerifiedAbsent"));
        api.Client.DefaultRequestHeaders.Add("X-Test-User", "alice");
        using var absent = await api.Client.GetAsync("/documents/attachments/" + actual.GetProperty("ActualResourceId").GetString());
        Assert.That(absent.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    private async Task<string> RunEvaluationAsync(params string[] args)
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--evaluate-detection", .. args]);
        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        return demo.StandardOutput;
    }

    private static void AssertEvaluationTotals(JsonElement report, int count)
    {
        var metrics = report.GetProperty("Metrics");
        var totals = metrics.GetProperty("Totals");
        Assert.That(totals.GetProperty("Planned").GetInt32(), Is.EqualTo(count));
        Assert.That(totals.GetProperty("Classified").GetInt32(), Is.EqualTo(count));
        Assert.That(totals.GetProperty("ExactAccuracy").GetDouble(), Is.EqualTo(1));
        Assert.That(metrics.GetProperty("ConfusionMatrix").EnumerateArray().Sum(item => item.GetProperty("Count").GetInt32()),
            Is.EqualTo(count));
        Assert.That(report.GetProperty("Mismatches").GetArrayLength(), Is.Zero);
    }

    [Test]
    public async Task Demo_WhenUnifiedDetectionAnalysisIsSelected_ReportsMixedProvenanceAndCounts()
    {
        var first = await RunUnifiedAnalysisAsync();
        Assert.That(await RunUnifiedAnalysisAsync(), Is.EqualTo(first));
        using var synthetic = JsonDocument.Parse(first);
        Assert.That(synthetic.RootElement.GetProperty("Total").GetInt32(), Is.EqualTo(8));
        using var combined = JsonDocument.Parse(await RunUnifiedAnalysisAsync("--authorized-lifecycle"));
        var report = combined.RootElement;
        var assessments = report.GetProperty("Assessments").EnumerateArray().ToArray();
        Assert.That(report.GetProperty("Total").GetInt32(), Is.EqualTo(10));
        Assert.That(report.GetProperty("Counts").EnumerateArray().Sum(item => item.GetProperty("Count").GetInt32()), Is.EqualTo(10));
        Assert.That(assessments.Select(item => item.GetProperty("Operation").GetString()).Distinct(),
            Is.EqualTo(new[] { "Read", "Write", "Delete" }));
        Assert.That(assessments.Take(8).Select(item => item.GetProperty("Source").GetString()), Is.All.EqualTo("Synthetic"));
        Assert.That(assessments.Skip(8).Select(item => item.GetProperty("Source").GetString()), Is.All.EqualTo("AuthorizedInMemoryLifecycle"));
        Assert.That(assessments.Select(item => item.GetProperty("Finding").GetProperty("Verdict").GetString()), Is.EqualTo(new[]
        {
            "NoViolationObserved", "NoViolationObserved", "ConfirmedViolation", "LimitedVerification",
            "NoViolationObserved", "ConfirmedViolation", "PotentialViolation", "LimitedVerification",
            "NoViolationObserved", "NoViolationObserved"
        }));
        Assert.That(report.GetProperty("Limitation").GetString(), Does.Contain("Synthetic"));
        var coverage = report.GetProperty("Coverage");
        Assert.That(coverage.GetProperty("SubmittedAssessments").GetInt32(), Is.EqualTo(10));
        Assert.That(coverage.GetProperty("ExecutedAssessments").GetInt32(), Is.EqualTo(2));
        Assert.That(coverage.GetProperty("SufficientEvidenceAssessments").GetInt32(), Is.EqualTo(8));
        Assert.That(coverage.GetProperty("UniqueFindings").GetInt32(), Is.Zero);
        Assert.That(report.GetProperty("Sections").ValueKind, Is.EqualTo(JsonValueKind.Null));
        foreach (var lifecycleAssessment in assessments.Skip(8))
        {
            var lifecycle = lifecycleAssessment.GetProperty("Lifecycle");
            Assert.That(lifecycle.GetProperty("ExecutionId").GetGuid(), Is.EqualTo(lifecycleAssessment.GetProperty("ExecutionId").GetGuid()));
            Assert.That(lifecycle.GetProperty("HasUnresolvedCleanup").GetBoolean(), Is.False);
            Assert.That(lifecycle.GetProperty("Relationships").GetArrayLength(), Is.GreaterThan(0));
        }
        Assert.That(combined.RootElement.GetRawText(), Does.Not.Contain("LastConfirmedState").And.Not.Contain("CredentialReference"));
        Assert.That(Directory.EnumerateFileSystemEntries(workspace.FullName), Is.Empty);
    }

    private async Task<string> RunUnifiedAnalysisAsync(params string[] arguments)
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--unified-detection-analysis", .. arguments]);
        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        return demo.StandardOutput;
    }

    [Test]
    public async Task Demo_WhenRecordedDeleteAnalysisIsSelected_ReportsScopedAbsenceEvidence()
    {
        var first = await RunRecordedDeleteAsync();
        Assert.That(await RunRecordedDeleteAsync(), Is.EqualTo(first));
        using var synthetic = JsonDocument.Parse(first);
        var examples = synthetic.RootElement.EnumerateArray().Select(item => item.GetProperty("Assessment")).ToArray();
        Assert.That(examples.Select(item => item.GetProperty("Source").GetString()), Is.All.EqualTo("Synthetic"));
        Assert.That(examples.Select(item => item.GetProperty("Finding").GetProperty("Verdict").GetString()), Is.EqualTo(new[]
        {
            "NoViolationObserved", "ConfirmedViolation", "ConfirmedViolation", "PotentialViolation", "NoViolationObserved",
            "LimitedVerification", "LimitedVerification", "LimitedVerification", "LimitedVerification", "LimitedVerification", "LimitedVerification"
        }));
        using var collected = JsonDocument.Parse(await RunRecordedDeleteAsync("--authorized-lifecycle"));
        var lifecycle = collected.RootElement.EnumerateArray().Last().GetProperty("Assessment");
        Assert.That(lifecycle.GetProperty("Source").GetString(), Is.EqualTo("AuthorizedInMemoryLifecycle"));
        Assert.That(lifecycle.GetProperty("BaselineVerified").GetBoolean(), Is.True);
        Assert.That(lifecycle.GetProperty("ResultingState").GetString(), Is.EqualTo("VerifiedAbsent"));
        Assert.That(lifecycle.GetProperty("Finding").GetProperty("Verdict").GetString(), Is.EqualTo("NoViolationObserved"));
        Assert.That(Directory.EnumerateFileSystemEntries(workspace.FullName), Is.Empty);
    }

    private async Task<string> RunRecordedDeleteAsync(params string[] arguments)
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--recorded-delete-analysis", .. arguments]);
        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        return demo.StandardOutput;
    }

    [Test]
    public async Task Demo_WhenRecordedWriteAnalysisIsSelected_ReportsDeterministicOfflineEvidence()
    {
        var first = await RunRecordedWriteAsync();
        var second = await RunRecordedWriteAsync();
        Assert.That(first, Is.EqualTo(second));
        using var synthetic = JsonDocument.Parse(first);
        var fixtures = synthetic.RootElement.EnumerateArray().ToArray();
        Assert.That(fixtures.Select(item => item.GetProperty("Assessment").GetProperty("Source").GetString()),
            Is.All.EqualTo("Synthetic"));
        Assert.That(fixtures.Select(item => item.GetProperty("Assessment").GetProperty("Finding").GetProperty("Verdict").GetString()),
            Is.EqualTo(new[] { "NoViolationObserved", "ConfirmedViolation", "LimitedVerification",
                "LimitedVerification", "NoViolationObserved", "PotentialViolation" }));
        using var collected = JsonDocument.Parse(await RunRecordedWriteAsync("--authorized-lifecycle"));
        var authorized = collected.RootElement.EnumerateArray().Last().GetProperty("Assessment");
        Assert.That(authorized.GetProperty("Source").GetString(), Is.EqualTo("AuthorizedLifecycle"));
        Assert.That(authorized.GetProperty("StateEvidence").GetString(), Is.EqualTo("IntendedChange"));
        Assert.That(authorized.GetProperty("Finding").GetProperty("Verdict").GetString(), Is.EqualTo("NoViolationObserved"));
        Assert.That(Directory.EnumerateFileSystemEntries(workspace.FullName), Is.Empty);
    }

    private async Task<string> RunRecordedWriteAsync(params string[] arguments)
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--recorded-write-analysis", .. arguments]);
        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        return demo.StandardOutput;
    }

    [Test]
    public async Task Demo_WhenRelatedResourceSequenceIsSelected_VerifiesStateAndRemovesChildBeforeParent()
    {
        var first = await RunRelatedResourceSequenceAsync();
        var second = await RunRelatedResourceSequenceAsync();
        Assert.That(second.Execution, Is.Not.EqualTo(first.Execution));
        Assert.That(second.Ids.Intersect(first.Ids), Is.Empty);
        Assert.That(second.Keys.Intersect(first.Keys), Is.Empty);
        Assert.That(Directory.EnumerateFileSystemEntries(workspace.FullName), Is.Empty);
    }

    [Test]
    public async Task Demo_WhenRelatedResourceHttpSequenceIsSelected_VerifiesStateAndIndependentAbsenceTwice()
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName, 5081);
        api.Client.DefaultRequestHeaders.Add("X-Test-User", "alice");

        var first = await RunRelatedResourceSequenceAsync("--related-resource-http-sequence");
        var second = await RunRelatedResourceSequenceAsync("--related-resource-http-sequence");

        Assert.That(second.Execution, Is.Not.EqualTo(first.Execution));
        Assert.That(second.Ids.Intersect(first.Ids), Is.Empty);
        Assert.That(second.Keys.Intersect(first.Keys), Is.Empty);
        foreach (var run in new[] { first, second })
        {
            using var document = await api.Client.GetAsync($"/documents/{run.Ids[0]:N}");
            using var attachment = await api.Client.GetAsync($"/documents/attachments/{run.Ids[1]:N}");
            Assert.That(document.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(attachment.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
        Assert.That(Directory.EnumerateFileSystemEntries(workspace.FullName), Is.Empty);
    }

    private async Task<(Guid Execution, Guid[] Ids, Guid[] Keys)> RunRelatedResourceSequenceAsync(
        string argument = "--related-resource-sequence")
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            [argument]);
        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        using var output = JsonDocument.Parse(demo.StandardOutput);
        var result = output.RootElement;
        Assert.That(result.GetProperty("Succeeded").GetBoolean(), Is.True);
        Assert.That(result.GetProperty("HasUnresolvedCleanup").GetBoolean(), Is.False);

        var resources = result.GetProperty("Resources").EnumerateArray().ToArray();
        var ids = resources.Select(resource => resource.GetProperty("Identity").GetProperty("Id").GetGuid()).ToArray();
        var keys = resources.Select(resource => resource.GetProperty("CreationKey").GetGuid()).ToArray();
        Assert.That(ids.Distinct().Count(), Is.EqualTo(2));
        Assert.That(keys.Distinct().Count(), Is.EqualTo(2));
        Assert.That(resources.Select(resource => resource.GetProperty("LastConfirmedState").GetProperty("Comparison").GetString()),
            Is.All.EqualTo("Absent"));
        var observations = resources[1].GetProperty("Observations").EnumerateArray().ToArray();
        Assert.That(observations[1].GetProperty("ParentVerified").GetBoolean(), Is.True);
        Assert.That(observations[1].GetProperty("ExpectedParent").GetProperty("Id").GetGuid(), Is.EqualTo(ids[0]));
        Assert.That(observations.Select(observation => observation.GetProperty("Comparison").GetString()),
            Is.EqualTo(new[] { "Initial", "Modified", "Absent" }));
        var deletes = result.GetProperty("History").EnumerateArray()
            .Where(entry => entry.GetProperty("Operation").GetString() == "Delete");
        Assert.That(deletes.Select(entry => entry.GetProperty("Resource").GetString()), Is.EqualTo(new[] { "attachment", "document" }));
        return (result.GetProperty("ExecutionId").GetGuid(), ids, keys);
    }

    [Test]
    public async Task Demo_WhenDocumentSequenceIsSelected_ReportsLifecycleAndLeavesNoDocument()
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName, 5081);
        api.Client.DefaultRequestHeaders.Add("X-Test-User", "alice");

        var first = await RunDocumentSequenceAsync(api.Client);
        var second = await RunDocumentSequenceAsync(api.Client);

        Assert.That(second.DocumentId, Is.Not.EqualTo(first.DocumentId));
        Assert.That(second.ExecutionId, Is.Not.EqualTo(first.ExecutionId));
        Assert.That(second.CreationKey, Is.Not.EqualTo(first.CreationKey));
        Assert.That(Directory.EnumerateFileSystemEntries(workspace.FullName), Is.Empty);
    }

    private async Task<(Guid DocumentId, Guid ExecutionId, Guid CreationKey)> RunDocumentSequenceAsync(HttpClient client)
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--document-sequence"], new Dictionary<string, string> { ["ALICE_TEST_USER"] = "alice" });

        var exitCode = await demo.WaitForExitAsync();

        Assert.That(exitCode, Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        using var output = JsonDocument.Parse(demo.StandardOutput);
        var result = output.RootElement;
        Assert.That(result.GetProperty("Succeeded").GetBoolean(), Is.True);
        var steps = result.GetProperty("Steps").EnumerateArray().ToArray();
        Assert.That(steps.Select(step => step.GetProperty("StepId").GetString()), Is.EqualTo(new[]
        {
            "create", "read-initial", "verify-initial", "update", "read-updated", "verify-updated", "delete", "verify-deleted"
        }));
        Assert.That(steps.Select(step => step.GetProperty("Outcome").GetString()), Is.All.EqualTo("Succeeded"));
        var id = steps[0].GetProperty("DocumentId").GetGuid();
        Assert.That(id, Is.Not.EqualTo(Guid.Empty));
        Assert.That(steps.Select(step => step.GetProperty("DocumentId").GetGuid()), Is.All.EqualTo(id));
        Assert.That(result.GetProperty("Cleanup").GetArrayLength(), Is.Zero);
        var lifecycle = result.GetProperty("Lifecycle");
        var resource = lifecycle.GetProperty("Resources").EnumerateArray().Single();
        var creationKey = resource.GetProperty("CreationKey").GetGuid();
        Assert.That(creationKey, Is.Not.EqualTo(Guid.Empty));
        Assert.That(resource.GetProperty("CreationRecovered").GetBoolean(), Is.False);
        Assert.That(resource.GetProperty("DocumentId").GetGuid(), Is.EqualTo(id));
        Assert.That(resource.GetProperty("State").GetString(), Is.EqualTo("AbsenceVerified"));
        Assert.That(resource.GetProperty("DeletionAcknowledged").GetBoolean(), Is.True);
        Assert.That(resource.GetProperty("AbsenceVerified").GetBoolean(), Is.True);
        Assert.That(resource.GetProperty("CleanupStatus").GetString(), Is.EqualTo("Completed"));
        Assert.That(lifecycle.GetProperty("HasUnresolvedCleanup").GetBoolean(), Is.False);
        var expected = resource.GetProperty("ExpectedOwnership");
        var observed = resource.GetProperty("ObservedOwnership");
        Assert.That(expected.GetProperty("Owner").GetString(), Is.EqualTo("alice"));
        Assert.That(observed.GetProperty("Owner").GetString(), Is.EqualTo("alice"));
        Assert.That(observed.GetProperty("Organization").GetString(), Is.EqualTo("org-a"));
        Assert.That(observed.GetProperty("OrganizationId").GetGuid(), Is.EqualTo(expected.GetProperty("OrganizationId").GetGuid()));
        Assert.That(observed.GetProperty("OrganizationMatches").GetBoolean(), Is.True);
        var history = lifecycle.GetProperty("History").EnumerateArray().ToArray();
        Assert.That(history.Select(item => item.GetProperty("Order").GetInt32()),
            Is.EqualTo(Enumerable.Range(1, history.Length)));
        Assert.That(history.Select(item => item.GetProperty("CreationKey").GetGuid()), Is.All.EqualTo(creationKey));
        Assert.That(history[^1].GetProperty("State").GetString(), Is.EqualTo("AbsenceVerified"));
        using var missing = await client.GetAsync($"/documents/{id:N}");
        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        return (id, lifecycle.GetProperty("ExecutionId").GetGuid(), creationKey);
    }

    [Test]
    public async Task Demo_WhenUsingDefaultReadConfiguration_PreservesVerdictCounts()
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName, 5081);
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName, [],
            new Dictionary<string, string> { ["ALICE_TEST_USER"] = "alice", ["BOB_TEST_USER"] = "bob" });

        var exitCode = await demo.WaitForExitAsync();

        Assert.That(exitCode, Is.Zero, demo.Diagnostics);
        using var output = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(workspace.FullName, "bola-report.json")));
        var verdicts = output.RootElement.GetProperty("Results").EnumerateArray()
            .Select(result => result.GetProperty("Verdict").GetString()).ToArray();
        Assert.That(verdicts, Is.EquivalentTo(Enumerable.Repeat("NoViolationObserved", 6)
            .Concat(Enumerable.Repeat("ConfirmedViolation", 2))));
    }

    [Test]
    public async Task Documents_WhenOwnerUsesCrud_CompletesTheResourceLifecycle()
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName);
        var client = api.Client;
        client.DefaultRequestHeaders.Add("X-Test-User", "alice");
        string? documentPath = null;

        try
        {
            using var created = await client.PostAsJsonAsync("/documents", new { title = "Initial title" });
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created), api.Diagnostics);
            var document = await created.Content.ReadFromJsonAsync<Document>();
            Assert.That(document, Is.Not.Null);
            Assert.That(Guid.TryParseExact(document!.Id, "N", out var id) && id != Guid.Empty, Is.True);
            documentPath = $"/documents/{document.Id}";
            Assert.That(created.Headers.Location?.OriginalString, Is.EqualTo(documentPath));
            Assert.That(document.Owner, Is.EqualTo("alice"));
            Assert.That(await ReadDocumentAsync(client, documentPath), Is.EqualTo(document));

            using var updated = await client.PutAsJsonAsync(documentPath, new { title = "Updated title" });
            Assert.That(updated.StatusCode, Is.EqualTo(HttpStatusCode.NoContent), api.Diagnostics);
            Assert.That(await ReadDocumentAsync(client, documentPath), Is.EqualTo(document with { Title = "Updated title" }));

            using var deleted = await client.DeleteAsync(documentPath);
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.NoContent), api.Diagnostics);
            var deletedPath = documentPath;
            documentPath = null;
            using var missing = await client.GetAsync(deletedPath);
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), api.Diagnostics);
        }
        finally
        {
            if (documentPath is not null)
                await TryDeleteDocumentAsync(client, documentPath);
        }
    }

    [Test]
    public async Task Demo_WhenOwnerReadsAuthorizedDocument_WritesSuccessfulReport()
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName, 5081);
        var (configuration, report) = await WriteConfigurationAsync(invalid: false);
        await using var demo = await StartDemoAsync(configuration, report, "alice");

        var exitCode = await demo.WaitForExitAsync();

        Assert.That(exitCode, Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        Assert.That(File.Exists(report), Is.True, demo.Diagnostics);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(report));
        var root = document.RootElement;
        Assert.That(root.GetProperty("CreatedAt").TryGetDateTimeOffset(out _), Is.True);
        Assert.That(root.GetProperty("Limitation").GetString(), Is.Not.Empty);
        var result = root.GetProperty("Results").EnumerateArray().Single();
        Assert.That(result.GetProperty("TestUser").GetString(), Is.EqualTo("alice"));
        Assert.That(result.GetProperty("ResourceId").GetString(), Is.EqualTo("doc-1"));
        Assert.That(result.GetProperty("Method").GetString(), Is.EqualTo("GET"));
        Assert.That(result.GetProperty("Path").GetString(), Is.EqualTo("/secure/documents/doc-1"));
        Assert.That(result.GetProperty("ExpectedAllowed").GetBoolean(), Is.True);
        Assert.That(result.GetProperty("Verdict").GetString(), Is.EqualTo("NoViolationObserved"));
        var response = result.GetProperty("Response");
        Assert.That(response.GetProperty("StatusCode").GetInt32(), Is.EqualTo(200));
        Assert.That(response.GetProperty("Error").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    [Test]
    public async Task Demo_WhenOpenApiOwnerReadIsSelected_ReportsFreshVerifiedEvidence()
    {
        await using var api = await LocalApiProcess.StartAsync(workspace.FullName, 5081);
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var configs = Path.Combine(directory!.FullName, "configs");
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName,
            ["--openapi-read-integration-demo",
                Path.Combine(configs, "openapi-owner-read.yaml"),
                Path.Combine(configs, "openapi-owner-read-mapping.json")],
            new Dictionary<string, string> { ["ALICE_TEST_USER"] = "alice" });
        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        using var document = JsonDocument.Parse(demo.StandardOutput);
        var root = document.RootElement;
        Assert.That(root.GetProperty("Outcome").GetString(), Is.EqualTo("Verified"));
        Assert.That(root.GetProperty("Observation").GetProperty("StatusCode").GetInt32(), Is.EqualTo(200));
        Assert.That(root.GetProperty("BaselineVerified").GetBoolean(), Is.True);
        var trace = root.GetProperty("Trace");
        Assert.That(trace.GetProperty("DeclaredPath").GetString(), Is.EqualTo("/documents/{documentId}"));
        Assert.That(trace.GetProperty("PolicyCase").GetProperty("ExpectedAllowed").GetBoolean(), Is.True);
        Assert.That(trace.GetProperty("PolicyCase").GetProperty("Context").GetString(), Is.EqualTo("Owner"));
        Assert.That(demo.StandardOutput, Does.Not.Contain("private document").And.Not.Contain("ALICE_TEST_USER"));
    }

    [Test]
    public async Task Demo_WhenReadEvidenceImprovementsIsSelected_ReportsOfflineEvidenceWithoutValues()
    {
        await using var demo = await TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName, ["--read-evidence-improvements-demo"]);
        Assert.That(await demo.WaitForExitAsync(), Is.Zero, demo.Diagnostics);
        Assert.That(demo.StandardError, Is.Empty, demo.Diagnostics);
        using var document = JsonDocument.Parse(demo.StandardOutput);
        var results = document.RootElement.GetProperty("Results").EnumerateArray()
            .ToDictionary(item => item.GetProperty("Name").GetString()!);
        Assert.That(results.Values.All(item => item.GetProperty("Passed").GetBoolean()), Is.True);
        Assert.That(results["EquivalentNested"].GetProperty("ProtectedDataMatched").GetBoolean(), Is.True);
        var partial = results["Partial"].GetProperty("Evidence").GetProperty("Actual");
        Assert.That(partial.GetProperty("ResourceIdentityVerified").GetBoolean(), Is.True);
        Assert.That(partial.GetProperty("ProtectedFields").GetString(), Is.EqualTo("Partial"));
        Assert.That(demo.StandardOutput, Does.Not.Contain("fixture-owner").And.Not.Contain("\"synthetic\""));
    }

    [Test]
    public async Task Demo_WhenIdentitiesAreNull_ExitsWithSafeValidationErrorAndNoReport()
    {
        const string syntheticCredential = "e2e-synthetic-credential-not-for-output";
        var (configuration, report) = await WriteConfigurationAsync(invalid: true);
        await using var demo = await StartDemoAsync(configuration, report, syntheticCredential);

        var exitCode = await demo.WaitForExitAsync();

        Assert.That(exitCode, Is.EqualTo(1), demo.Diagnostics);
        Assert.That(demo.Diagnostics, Does.Contain("[CFG_REQUIRED_COLLECTION] identities:"));
        Assert.That(demo.Diagnostics, Does.Not.Contain(syntheticCredential));
        Assert.That(File.Exists(report), Is.False);
    }

    private static async Task<Document?> ReadDocumentAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return await response.Content.ReadFromJsonAsync<Document>();
    }

    private static async Task TryDeleteDocumentAsync(HttpClient client, string path)
    {
        try
        {
            using var response = await client.DeleteAsync(path);
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
                TestContext.Out.WriteLine($"Document cleanup returned HTTP {(int)response.StatusCode}.");
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            TestContext.Out.WriteLine($"Explicit document cleanup did not complete: {error.Message}");
        }
        // Stopping the owned API also discards its in-memory store.
    }

    private Task<TestProcess> StartDemoAsync(string configuration, string report, string credential) =>
        TestProcess.StartAsync("src", "BolaDetector.Demo", workspace.FullName, [configuration, report],
            new Dictionary<string, string> { ["ALICE_TEST_USER"] = credential });

    private async Task<(string Configuration, string Report)> WriteConfigurationAsync(bool invalid)
    {
        var fixturePath = Path.Combine(TestContext.CurrentContext.TestDirectory, "demo-detection.json");
        var config = JsonNode.Parse(await File.ReadAllTextAsync(fixturePath))!.AsObject();
        var owner = Find(config, "identities", entry => entry["name"]?.GetValue<string>() == "alice");
        var resource = Find(config, "resources", entry => entry["id"]?.GetValue<string>() == "doc-1");
        var operation = Find(config, "operations",
            entry => entry["operation"]?["path"]?.GetValue<string>() == "/secure/documents/{id}");
        config["identities"] = invalid ? null : new JsonArray(owner.DeepClone());
        config["resources"] = new JsonArray(resource.DeepClone());
        config["operations"] = new JsonArray(operation.DeepClone());

        var configuration = Path.Combine(workspace.FullName, "input.json");
        await File.WriteAllTextAsync(configuration, config.ToJsonString());
        return (configuration, Path.Combine(workspace.FullName, "report.json"));
    }

    private static JsonObject Find(JsonObject config, string collection, Func<JsonObject, bool> match) =>
        config[collection]!.AsArray().OfType<JsonObject>().Single(match);

    private sealed record Document(string Id, string Owner, string Title);
}
