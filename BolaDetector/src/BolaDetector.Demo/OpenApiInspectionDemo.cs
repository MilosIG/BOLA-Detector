using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class OpenApiInspectionDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken, bool discover = false)
    {
        var registrations = new ServiceCollection();
        if (discover)
            registrations.AddOpenApiDiscovery();
        else
            registrations.AddOpenApiInspection();
        using var provider = registrations.BuildServiceProvider();
        var inspector = provider.GetRequiredService<IOpenApiInspector>();
        var result = args.Length == 1
            ? await inspector.InspectFileAsync(args[0], cancellationToken)
            : new OpenApiInspectionResult(null, [new("OA_ARGUMENT", OpenApiDiagnosticSeverity.Error, "/", "Provide exactly one local specification path.")]);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        if (discover)
        {
            var discovery = provider.GetRequiredService<DiscoverOpenApi>().Execute(result, cancellationToken);
            Console.WriteLine(JsonSerializer.Serialize(discovery, options));
            return discovery.Succeeded ? 0 : 1;
        }
        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return result.Succeeded ? 0 : 1;
    }
}
