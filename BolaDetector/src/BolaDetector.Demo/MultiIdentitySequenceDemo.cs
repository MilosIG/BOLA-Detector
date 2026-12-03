using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class MultiIdentitySequenceDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken, bool runtimeEvidence = false,
        bool reproduce = false)
    {
        if (args.Length != 3)
            throw new ArgumentException("Provide the local CRUD OpenAPI specification, mapping and sequence paths.");

        var sequence = await new JsonMultiIdentityReadSequenceLoader().LoadAsync(args[2], cancellationToken);
        var services = new ServiceCollection().AddBolaDetection().AddOpenApiWorkflowValidation().AddLocalHttpRelatedResourceSequences();
        if (runtimeEvidence || reproduce)
            services.AddUnifiedDetectionAnalysis();
        services.AddSingleton<ITestCredentialProvider, OwnerCredentials>();
        services.AddSingleton<ILifecycleReadEvidenceVerifier, JsonReadEvidenceVerifier>();
        services.AddTransient<RunMultiIdentityReadSequence>();
        if (reproduce)
        {
            services.AddSingleton<TraceFindingEvidence>();
            services.AddTransient<ReproduceAuthorizedSequence>();
        }
        using var provider = services.BuildServiceProvider();
        var result = await provider.GetRequiredService<RunMultiIdentityReadSequence>().ExecuteAsync(args[0], args[1], sequence, cancellationToken);
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };
        if (reproduce)
            return await ReproduceAsync(args, result, provider, options, cancellationToken);

        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return result.Outcome switch
        {
            OpenApiLifecycleReadOutcome.Verified => 0,
            OpenApiLifecycleReadOutcome.Invalid => 1,
            OpenApiLifecycleReadOutcome.Cancelled => 130,
            _ => 2
        };
    }

    private static async Task<int> ReproduceAsync(string[] args, MultiIdentityReadResult original, IServiceProvider services,
        JsonSerializerOptions options, CancellationToken cancellationToken)
    {
        const string sequenceId = "controlled-runtime-evidence";
        var reproduction = services.GetRequiredService<ReproduceAuthorizedSequence>();
        var trace = services.GetRequiredService<TraceFindingEvidence>().FromRuntime(sequenceId, original);
        var preparation = reproduction.Prepare(sequenceId, "alice-owner-read", original);
        var negative = reproduction.Prepare(sequenceId, "cross-organization-policy", original);
        var fresh = preparation.Definition is null ? null :
            await reproduction.ExecuteAsync(args[0], args[1], preparation.Definition, cancellationToken);
        var freshTrace = fresh?.Fresh;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Outcome = fresh?.Outcome ?? preparation.Rejection,
            Original = trace,
            OriginalCleanup = original.Lifecycle,
            Preparation = preparation,
            NegativeCase = negative,
            Reproduction = fresh,
            Limitations = new[]
            {
                "OpenAPI runtime dispatch covers the supported local owner Read.",
                "Write and Delete use controlled attachment operations.",
                "Denied expectations remain policy-only.",
                "Actual vulnerability reproduction and sequence minimization remain outstanding."
            },
            Validation = new
            {
                OriginalTraceComplete = trace.Complete,
                FreshTraceComplete = freshTrace?.Complete,
                FreshBindingsIndependent = freshTrace is { ExecutionId: not null } &&
                    trace.ExecutionId.HasValue && !trace.Bindings.IsEmpty && !freshTrace.Bindings.IsEmpty
                    ? (bool?)(trace.ExecutionId != freshTrace.ExecutionId && !trace.Bindings.Select(binding => binding.Identity.Id)
                        .Intersect(freshTrace.Bindings.Select(binding => binding.Identity.Id)).Any())
                    : null,
                OriginalEvidence = trace.Steps.ToLookup(step => step.EvidenceStatus)
                    .Select(group => new { Status = group.Key, Count = group.Count() }),
                FreshEvidence = freshTrace?.Steps.ToLookup(step => step.EvidenceStatus)
                    .Select(group => new { Status = group.Key, Count = group.Count() })
            }
        }, options));
        if (cancellationToken.IsCancellationRequested)
            return 130;
        if (original.Outcome == OpenApiLifecycleReadOutcome.Invalid || fresh?.Outcome == ReproductionOutcome.InvalidInput)
            return 1;
        return fresh?.Outcome == ReproductionOutcome.ReproducedAuthorizedBehavior && negative.Rejection == ReproductionOutcome.Unsupported ? 0 : 2;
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
