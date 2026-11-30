using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class OpenApiMappingDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        using var provider = new ServiceCollection().AddOpenApiAuthorizationMapping().BuildServiceProvider();
        var result = args.Length == 2 ? await MapAsync(provider, args, cancellationToken)
            : new OpenApiMappingResult(null, null, OpenApiMappingOutcome.Failed, [], [], [], [],
                [new("OM_ARGUMENT", OpenApiDiagnosticSeverity.Error, "$", "Provide a local OpenAPI path and a local mapping path.")]);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return result.Succeeded ? 0 : 1;
    }

    private static async Task<OpenApiMappingResult> MapAsync(IServiceProvider provider, string[] args, CancellationToken cancellationToken)
    {
        var inspection = await provider.GetRequiredService<IOpenApiInspector>().InspectFileAsync(args[0], cancellationToken);
        var discovery = provider.GetRequiredService<DiscoverOpenApi>().Execute(inspection, cancellationToken);
        var mapper = provider.GetRequiredService<MapOpenApiAuthorization>();
        if (!discovery.Succeeded)
            return mapper.Execute(discovery, null, null, cancellationToken);
        try
        {
            var (mapping, model) = await provider.GetRequiredService<IOpenApiMappingLoader>().LoadAsync(args[1], cancellationToken);
            return mapper.Execute(discovery, mapping, model, cancellationToken);
        }
        catch (ConfigurationValidationException exception)
        {
            return new(null, discovery.Specification, OpenApiMappingOutcome.Failed, [], [], [],
                [.. discovery.Operations.Select(item => item.Key)],
                [.. exception.Errors.Select(item => new OpenApiInspectionDiagnostic(item.Code, OpenApiDiagnosticSeverity.Error, item.Path, item.Message))]);
        }
    }
}
