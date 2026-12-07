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
        bool reproduce = false, bool generate = false, bool verification = false, bool stateChanges = false)
    {
        var captureMode = verification && !stateChanges &&
            (args.Length == 4 || (args.Length == 5 && args[4] == "--review-redacted") ||
                (args.Length == 7 && args[4] == "--redact-to") ||
                (args.Length == 8 && args[4] == "--compare-captures"));
        if (args.Length != 3 && !captureMode)
            throw new ArgumentException("Provide the local CRUD OpenAPI specification, mapping and sequence paths.");

        var services = new ServiceCollection().AddBolaDetection().AddOpenApiWorkflowValidation().AddLocalHttpRelatedResourceSequences();
        if (runtimeEvidence || reproduce || generate)
            services.AddUnifiedDetectionAnalysis();
        services.AddSingleton<ITestCredentialProvider, OwnerCredentials>();
        services.AddSingleton<ILifecycleReadEvidenceVerifier, JsonReadEvidenceVerifier>();
        services.AddTransient<RunMultiIdentityReadSequence>();
        if (generate)
        {
            services.AddTransient<GenerateExecutableSequence>();
            services.AddSingleton<TraceFindingEvidence>();
        }
        if (verification)
        {
            services.AddTransient<VerifyControlledAuthorization>();
            services.AddTransient<CompareFindingCaptures>();
        }
        if (reproduce)
        {
            services.AddSingleton<TraceFindingEvidence>();
            services.AddTransient<ReproduceAuthorizedSequence>();
        }
        using var provider = services.BuildServiceProvider();
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };
        if (generate)
            return await GenerateAsync(args, provider, options, verification, stateChanges, cancellationToken);

        var sequence = await new JsonMultiIdentityReadSequenceLoader().LoadAsync(args[2], cancellationToken);
        var result = await provider.GetRequiredService<RunMultiIdentityReadSequence>().ExecuteAsync(args[0], args[1], sequence, cancellationToken);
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

    private static async Task<int> GenerateAsync(string[] args, IServiceProvider services, JsonSerializerOptions options, bool verification,
        bool stateChanges,
        CancellationToken cancellationToken)
    {
        LifecycleGenerationConfiguration configuration;
        FixtureReadCapture? capture = null;
        FixtureReadCapture? comparisonCapture = null;
        VulnerabilityFinding? finding = null;
        RedactedCaptureArtifact? redacted = null;
        CaptureExportMetadata? export = null;
        try
        {
            var loader = new JsonMultiIdentityReadSequenceLoader();
            configuration = await loader.LoadGenerationAsync(args[2], cancellationToken);
            if (args.Length == 5)
                redacted = await new RedactedCaptureJson().LoadVerifiedAsync(args[3], cancellationToken);
            else if (args.Length >= 4)
                capture = await loader.LoadCaptureAsync(args[3], discardUnrecognizedFields: args.Length == 7, cancellationToken);
            if (args.Length == 7)
                export = await new RedactedCaptureJson().LoadExportMetadataAsync(args[6], cancellationToken);
            if (args.Length == 8)
            {
                if (!Guid.TryParse(args[6], out var findingId) || !Guid.TryParse(args[7], out var originalExecutionId))
                    throw new ArgumentException("Finding and original execution GUIDs are required.");
                finding = new(findingId, originalExecutionId, FindingVerdict.ConfirmedViolation, "");
                comparisonCapture = await loader.LoadCaptureAsync(args[5], cancellationToken);
            }
        }
        catch (InvalidDataException error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Diagnostic = new TraceDiagnostic("CV_ARTIFACT", null, error.Message) }, options));
            return 1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Generation = new
                {
                    Outcome = ExecutableGenerationOutcome.Invalid,
                    Diagnostics = new[] { new OpenApiInspectionDiagnostic("EG_INPUT", OpenApiDiagnosticSeverity.Error, "$",
                        "The local lifecycle configuration or captured observations could not be read.") }
                }
            }, options));
            return 1;
        }

        var generated = await services.GetRequiredService<GenerateExecutableSequence>().ExecuteAsync(args[0], args[1], configuration, cancellationToken);
        if (comparisonCapture is not null)
        {
            var comparison = services.GetRequiredService<CompareFindingCaptures>().Execute(generated, finding!, capture!, comparisonCapture);
            Console.WriteLine(JsonSerializer.Serialize(new { Workflow = generated.Workflow?.Outcome, Comparison = comparison }, options));
            return generated.Outcome switch
            {
                ExecutableGenerationOutcome.Invalid => 1,
                ExecutableGenerationOutcome.Cancelled => 130,
                _ => comparison.Outcome switch
                {
                    FindingCaptureComparisonOutcome.ConsistentEvidence => 0,
                    FindingCaptureComparisonOutcome.InvalidReference => 1,
                    _ => 2
                }
            };
        }
        if (capture is not null || redacted is not null)
        {
            var verifier = services.GetRequiredService<VerifyControlledAuthorization>();
            var correlation = redacted is null
                ? verifier.FromCapture(generated, capture!)
                : verifier.FromRedactedCapture(generated, redacted.Payload);
            if (export is not null)
            {
                var payload = verifier.PrepareRedactedCapture(generated, capture!, export.Producer, DateTimeOffset.UtcNow);
                if (payload is null)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { correlation.Diagnostic }, options));
                    return 2;
                }
                try
                {
                    redacted = await new RedactedCaptureJson().WriteAsync(args[5], payload, export.Secrets, cancellationToken);
                    correlation = verifier.FromRedactedCapture(generated, redacted.Payload);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        Diagnostic = new TraceDiagnostic("CV_EXPORT", null, "The redacted capture could not be exported.")
                    }, options));
                    return 1;
                }
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Generation = redacted is null ? (object)generated : new { generated.Outcome, generated.Workflow, generated.Diagnostics },
                LogicalVerification = verifier.FromExecution(generated, null),
                CapturedVerification = correlation.Verification,
                correlation.Diagnostic,
                RedactedCapture = redacted,
                Cleanup = "Unavailable in the supplied evidence",
                Limitation = "Capture metadata is supplied by its producer. A digest checks integrity without authenticating the producer. Review executes no HTTP requests."
            }, options));
            return generated.Outcome switch
            {
                ExecutableGenerationOutcome.Invalid => 1,
                ExecutableGenerationOutcome.Cancelled => 130,
                _ => correlation.Verification?.EvidenceStatus == TraceEvidenceStatus.Complete ? 0 : 2
            };
        }

        var execution = generated.SequenceValidated
            ? await services.GetRequiredService<RunMultiIdentityReadSequence>().ExecuteGeneratedAsync(generated, cancellationToken)
            : null;
        var trace = execution is null ? null : services.GetRequiredService<TraceFindingEvidence>().FromRuntime("generated-owner-sequence", execution);
        if (verification)
        {
            var cases = services.GetRequiredService<VerifyControlledAuthorization>().FromExecution(generated, execution)
                .Where(item => stateChanges || item.OperationType == AssessmentOperation.Read).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Generation = generated,
                Execution = execution,
                Trace = trace,
                Verification = cases,
                StateChangeCoverage = stateChanges ? cases.Where(item => item.StateChangeCoverage.HasValue)
                    .GroupBy(item => new { item.OperationType, item.Source, item.StateChangeCoverage })
                    .Select(group => new { group.Key.OperationType, group.Key.Source, Coverage = group.Key.StateChangeCoverage, Count = group.Count() })
                    .ToArray() : null,
                VerdictCounts = cases.Where(item => item.Verdict.HasValue).GroupBy(item => item.Verdict)
                    .Select(group => new { Verdict = group.Key, Count = group.Count() }),
                Limitations = new[] { stateChanges
                    ? "Live observations cover local owner document Reads and controlled owner attachment mutations. Other contexts remain logical."
                    : "Live observations cover local owner Reads. Other contexts remain logical in this demonstration." }
            }, options));
        }
        else
            Console.WriteLine(JsonSerializer.Serialize(new { Generation = generated, Execution = execution, Trace = trace }, options));
        if (generated.Outcome == ExecutableGenerationOutcome.Cancelled || execution?.Outcome == OpenApiLifecycleReadOutcome.Cancelled)
            return 130;
        if (generated.Outcome == ExecutableGenerationOutcome.Invalid || execution?.Outcome == OpenApiLifecycleReadOutcome.Invalid)
            return 1;
        return generated.Outcome == ExecutableGenerationOutcome.Generated &&
            execution?.Outcome == OpenApiLifecycleReadOutcome.Verified && trace?.Complete == true ? 0 : 2;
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
