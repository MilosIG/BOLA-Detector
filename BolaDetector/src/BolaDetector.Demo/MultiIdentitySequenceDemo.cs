using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class MultiIdentitySequenceDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken, bool runtimeEvidence = false)
    {
        if (args.Length != 3)
            throw new ArgumentException("Provide the local CRUD OpenAPI specification, mapping and sequence paths.");

        var sequence = await new JsonMultiIdentityReadSequenceLoader().LoadAsync(args[2], cancellationToken);
        var services = new ServiceCollection().AddBolaDetection().AddOpenApiWorkflowValidation().AddLocalHttpRelatedResourceSequences();
        if (runtimeEvidence)
            services.AddUnifiedDetectionAnalysis();
        services.AddSingleton<ITestCredentialProvider, OwnerCredentials>();
        services.AddSingleton<ILifecycleReadEvidenceVerifier, JsonReadEvidenceVerifier>();
        services.AddTransient<RunMultiIdentityReadSequence>();
        using var provider = services.BuildServiceProvider();
        var result = await provider.GetRequiredService<RunMultiIdentityReadSequence>().ExecuteAsync(args[0], args[1], sequence, cancellationToken);
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        }));
        return result.Outcome switch
        {
            OpenApiLifecycleReadOutcome.Verified => 0,
            OpenApiLifecycleReadOutcome.Invalid => 1,
            OpenApiLifecycleReadOutcome.Cancelled => 130,
            _ => 2
        };
    }

    private sealed class OwnerCredentials : ITestCredentialProvider
    {
        private readonly EnvironmentTestCredentialProvider environment = new();

        public string Resolve(TestIdentity identity)
        {
            var value = environment.Resolve(identity);
            if (!LocalCrudOwnerProfile.Supports(new(value, identity)))
                throw new InvalidOperationException("The assigned local fixture owner credential is required.");
            return value;
        }
    }
}
