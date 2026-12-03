using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class OpenApiLifecycleReadDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length != 2)
            throw new ArgumentException("Provide the local CRUD Read specification and mapping paths.");

        var services = new ServiceCollection().AddBolaDetection().AddOpenApiWorkflowValidation().AddLocalHttpRelatedResourceSequences();
        services.AddSingleton<ITestCredentialProvider, OpenApiOwnerReadDemo.FixtureOwnerCredentialProvider>();
        services.AddSingleton<ILifecycleReadEvidenceVerifier, JsonReadEvidenceVerifier>();
        services.AddTransient<ObserveOpenApiLifecycleRead>();
        using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<ObserveOpenApiLifecycleRead>().ExecuteAsync(
            args[0], args[1], "GET /documents/{documentId}", cancellationToken);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return result.Outcome switch
        {
            OpenApiLifecycleReadOutcome.Verified => 0,
            OpenApiLifecycleReadOutcome.Invalid => 1,
            OpenApiLifecycleReadOutcome.Cancelled => 130,
            _ => 2
        };
    }
}
