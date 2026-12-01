using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class OpenApiWorkflowDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().BuildServiceProvider();
        var result = args.Length == 2
            ? await provider.GetRequiredService<ValidateOpenApiWorkflow>().ExecuteAsync(args[0], args[1], cancellationToken)
            : new OpenApiWorkflowResult(null, OpenApiWorkflowOutcome.Failed,
                [.. Enum.GetValues<OpenApiWorkflowStage>().Select(stage => new OpenApiWorkflowStageResult(stage, OpenApiStageStatus.NotExecuted, null))],
                null, null, null, null, null,
                [new("OW_ARGUMENT", OpenApiDiagnosticSeverity.Error, "$", "Provide a local OpenAPI path and a local mapping path.")]);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return result.Succeeded ? 0 : 1;
    }
}
