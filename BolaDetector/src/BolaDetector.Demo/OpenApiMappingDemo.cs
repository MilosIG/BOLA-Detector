using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class OpenApiMappingDemo
{
    internal enum ReportKind { Mapping, Coverage, VerificationPlan }

    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken, ReportKind kind = ReportKind.Mapping)
    {
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().BuildServiceProvider();
        var (report, succeeded) = args.Length == 2 ? await EvaluateAsync()
            : ReportMapping(new OpenApiMappingResult(null, null, OpenApiMappingOutcome.Failed, [], [], [], [],
                [new("OM_ARGUMENT", OpenApiDiagnosticSeverity.Error, "$", "Provide a local OpenAPI path and a local mapping path.")]));
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(report, options));
        return succeeded ? 0 : 1;

        (object Report, bool Succeeded) ReportMapping(OpenApiMappingResult result) => kind == ReportKind.Mapping
            ? (result, result.Succeeded)
            : ReportCoverage(OpenApiCoverageResult.FromMappingFailure(result));

        (object Report, bool Succeeded) ReportCoverage(OpenApiCoverageResult coverage)
        {
            if (kind == ReportKind.Coverage)
                return (coverage, coverage.Succeeded);

            var plan = provider.GetRequiredService<PlanOpenApiVerification>().Execute(coverage, cancellationToken);
            return (plan, plan.Succeeded);
        }

        async Task<(object Report, bool Succeeded)> EvaluateAsync()
        {
            var inspection = await provider.GetRequiredService<IOpenApiInspector>().InspectFileAsync(args[0], cancellationToken);
            var discovery = provider.GetRequiredService<DiscoverOpenApi>().Execute(inspection, cancellationToken);
            var workflow = provider.GetRequiredService<ValidateOpenApiWorkflow>();
            return kind == ReportKind.Mapping
                ? ReportMapping(await workflow.ExecuteMappingAsync(discovery, args[1], cancellationToken))
                : ReportCoverage(await workflow.ExecuteCoverageAsync(discovery, args[1], cancellationToken));
        }
    }
}
