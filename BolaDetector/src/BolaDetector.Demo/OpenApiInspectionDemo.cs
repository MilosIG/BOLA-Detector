using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class OpenApiInspectionDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        using var provider = new ServiceCollection().AddOpenApiInspection().BuildServiceProvider();
        var inspector = provider.GetRequiredService<IOpenApiInspector>();
        var result = args.Length == 1
            ? await inspector.InspectFileAsync(args[0], cancellationToken)
            : new OpenApiInspectionResult(null, [new("OA_ARGUMENT", OpenApiDiagnosticSeverity.Error, "/", "Provide exactly one local specification path.")]);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return result.Succeeded ? 0 : 1;
    }
}
