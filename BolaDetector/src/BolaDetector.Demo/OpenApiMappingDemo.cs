using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class OpenApiMappingDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken, bool analyzeCoverage = false)
    {
        using var provider = new ServiceCollection().AddOpenApiCoverageAnalysis().BuildServiceProvider();
        var (report, succeeded) = args.Length == 2 ? await EvaluateAsync()
            : ReportMapping(new OpenApiMappingResult(null, null, OpenApiMappingOutcome.Failed, [], [], [], [],
                [new("OM_ARGUMENT", OpenApiDiagnosticSeverity.Error, "$", "Provide a local OpenAPI path and a local mapping path.")]));
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(report, options));
        return succeeded ? 0 : 1;

        (object Report, bool Succeeded) ReportMapping(OpenApiMappingResult result) => analyzeCoverage
            ? (OpenApiCoverageResult.FromMappingFailure(result), false)
            : (result, result.Succeeded);

        async Task<(object Report, bool Succeeded)> EvaluateAsync()
        {
            var inspection = await provider.GetRequiredService<IOpenApiInspector>().InspectFileAsync(args[0], cancellationToken);
            var discovery = provider.GetRequiredService<DiscoverOpenApi>().Execute(inspection, cancellationToken);
            var mapper = provider.GetRequiredService<MapOpenApiAuthorization>();
            if (!discovery.Succeeded)
                return ReportMapping(mapper.Execute(discovery, null, null, cancellationToken));
            try
            {
                var (mapping, model) = await provider.GetRequiredService<IOpenApiMappingLoader>().LoadAsync(args[1], cancellationToken);
                if (!analyzeCoverage)
                    return ReportMapping(mapper.Execute(discovery, mapping, model, cancellationToken));

                var coverage = provider.GetRequiredService<AnalyzeOpenApiCoverage>().Execute(discovery, mapping, model, cancellationToken);
                return (coverage, coverage.Succeeded);
            }
            catch (ConfigurationValidationException exception)
            {
                return ReportMapping(new(null, discovery.Specification, OpenApiMappingOutcome.Failed, [], [], [],
                    [.. discovery.Operations.Select(item => item.Key)],
                    [.. exception.Errors.Select(item => new OpenApiInspectionDiagnostic(item.Code, OpenApiDiagnosticSeverity.Error, item.Path, item.Message))]));
            }
        }
    }
}
