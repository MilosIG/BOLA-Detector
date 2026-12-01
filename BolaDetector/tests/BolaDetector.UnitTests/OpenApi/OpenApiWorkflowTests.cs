using BolaDetector.Application;
using BolaDetector.Engine;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class OpenApiWorkflowTests
{
    [TestCase(false, "OA_VERSION", OpenApiWorkflowStage.Inspection)]
    [TestCase(true, "OM_VERSION", OpenApiWorkflowStage.Mapping)]
    public async Task ExecuteAsync_StopsAfterFailedPrerequisite(bool validInspection, string code, OpenApiWorkflowStage failed)
    {
        var input = new LocalInputs(validInspection);
        var oracle = new AuthorizationOracle();
        var mapper = new MapOpenApiAuthorization(oracle);
        var workflow = new ValidateOpenApiWorkflow(input, new(), input, mapper, new(mapper, oracle), new(), new());

        var result = await workflow.ExecuteAsync("spec.json", "map.json");

        Assert.That(input.Calls, Is.EqualTo(validInspection ? new[] { "inspect", "load" } : new[] { "inspect" }));
        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.Plan, Is.Null);
        Assert.That(result.Stages.Select(item => item.Status), Is.EqualTo(Enum.GetValues<OpenApiWorkflowStage>()
            .Select(stage => stage < failed ? OpenApiStageStatus.Completed
                : stage == failed ? OpenApiStageStatus.Failed : OpenApiStageStatus.NotExecuted)));
        Assert.That(result.Diagnostics.Count(item => item.Code == code), Is.EqualTo(1));
        Assert.ThrowsAsync<OperationCanceledException>(() => workflow.ExecuteAsync("spec.json", "map.json", new CancellationToken(true)));
        Assert.That(input.Calls.Count, Is.EqualTo(validInspection ? 2 : 1));
    }

    [TestCase("identity", "OW_SPECIFICATION")]
    [TestCase("key", "OW_CASES")]
    [TestCase("rule", "OW_RULES")]
    [TestCase("decision", "OW_CASES")]
    [TestCase("count", "OW_CASES")]
    [TestCase("duplicate", "OW_CASE_IDS")]
    [TestCase("gap", "OW_CONTEXTS")]
    [TestCase("excluded", "OW_EXCLUSIONS")]
    [TestCase("parameter", "OW_PARAMETER_CONTRACT")]
    public void Consistency_DetectsDriftBetweenIndividuallyProducedStages(string fault, string diagnostic)
    {
        const string key = "GET /documents/{documentId}";
        var parameter = new OpenApiParameterMetadata("documentId", "path", true, OpenApiParameterOrigin.PathItem,
            new("string", "uuid", null, null), null);
        var metadata = new OpenApiOperationMetadata("GET", "read", null, [], [parameter], null, [], OpenApiSecurityMode.Inherited, []);
        var specification = new OpenApiSpecification("3.0.3", "Fixture", "1", [],
            [new("/documents/{documentId}", [], [metadata])], [], [], []);
        var discovery = new DiscoverOpenApi().Execute(new(specification, []));
        var binding = new OpenApiIdentifierBinding("documentId", "path", "/documents", OpenApiIdentifierRole.Target);
        var rule = new BolaDetector.Domain.AccessRule("document", "read", true, true);
        var operation = new OpenApiOperationMapping(key, OpenApiOperationMeaning.Read, "/documents", "/documents", new("document", "read"), [binding]);
        var mapping = new OpenApiMappingResult(1, discovery.Specification, OpenApiMappingOutcome.Valid,
            [new("/documents", "document")], [], [new(discovery.Operations.Single(), operation, rule)], [], []);
        var summary = new OpenApiOperationCoverage(key, rule, [new(AuthorizationContext.Owner, true, 2)],
            [AuthorizationContext.SameOrganizationNonOwner, AuthorizationContext.CrossOrganization]);
        var coverage = new OpenApiCoverageResult(new("3.0.3", "Fixture", "1"), OpenApiMappingOutcome.Valid,
            OpenApiCoverageOutcome.Analyzed, [summary], [], []);
        var plan = new PlanOpenApiVerification().Execute(coverage);
        var validator = new ValidateOpenApiStageConsistency();
        Assert.That(validator.Execute(specification, discovery, mapping, coverage, plan).Succeeded, Is.True);
        var item = plan.Cases.Single();
        plan = fault switch
        {
            "identity" => plan with { Specification = plan.Specification! with { ApiVersion = "2" } },
            "key" => plan with { Cases = [item with { OperationKey = "GET /other/{id}" }] },
            "decision" => plan with { Cases = [item with { ExpectedAllowed = false }] },
            "count" => plan with { Cases = [item with { RepresentedPolicyCaseCount = 7 }] },
            "duplicate" => plan with { Cases = [item, item] },
            "gap" => plan with { OperationGaps = [] },
            "excluded" => plan with { ExcludedOperations = [new(key, "Unexpected exclusion.")] },
            _ => plan
        };
        if (fault == "rule")
            coverage = coverage with { Operations = [summary with { Rule = rule with { RequireOwner = false } }] };
        if (fault == "parameter")
            specification = specification with
            {
                Paths = [new("/documents/{documentId}", [], [metadata with { Parameters = [parameter with { Origin = OpenApiParameterOrigin.Operation }] }])]
            };

        var result = validator.Execute(specification, discovery, mapping, coverage, plan);

        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.Diagnostics.Select(item => item.Code), Does.Contain(diagnostic));
    }

    private sealed class LocalInputs(bool validInspection) : IOpenApiInspector, IOpenApiMappingLoader
    {
        public List<string> Calls { get; } = [];

        public OpenApiInspectionResult Inspect(string document, OpenApiDocumentFormat format, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The workflow must use the file inspection port.");

        public Task<OpenApiInspectionResult> InspectFileAsync(string path, CancellationToken cancellationToken = default)
        {
            Calls.Add("inspect");
            return Task.FromResult<OpenApiInspectionResult>(validInspection
                ? new(new("3.0.3", "Fixture", "1", [], [], [], [], []), [])
                : new(null, [new("OA_VERSION", OpenApiDiagnosticSeverity.Error, "$", "Unsupported version.")]));
        }

        public Task<(OpenApiMappingConfiguration Mapping, ValidatedDetectionConfiguration Model)> LoadAsync(string path,
            CancellationToken cancellationToken)
        {
            Calls.Add("load");
            throw new ConfigurationValidationException([new("OM_VERSION", "version", "Unsupported version.")]);
        }
    }
}
