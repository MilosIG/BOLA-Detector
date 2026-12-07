using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Demo;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

var configPath = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "demo-detection.json");
var outputPath = args.Length > 1 ? args[1] : "bola-report.json";
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
try
{
    if (args.FirstOrDefault() == "--regression-sequence-reduction-demo")
        return RegressionSequenceReductionDemo.Run(Console.Out, args.Skip(1).Contains("--validate-execution", StringComparer.Ordinal));

    if (args.FirstOrDefault() == "--openapi-finding-integration-demo")
        return await OpenApiFindingIntegrationDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--inspect-openapi")
        return await OpenApiInspectionDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--discover-openapi")
        return await OpenApiInspectionDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token, discover: true);

    if (args.FirstOrDefault() == "--map-openapi")
        return await OpenApiMappingDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--analyze-openapi-coverage")
        return await OpenApiMappingDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token, OpenApiMappingDemo.ReportKind.Coverage);

    if (args.FirstOrDefault() == "--plan-openapi-verification")
        return await OpenApiMappingDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token, OpenApiMappingDemo.ReportKind.VerificationPlan);

    if (args.FirstOrDefault() == "--read-evidence-improvements-demo")
        return ReadEvidenceImprovementsDemo.Run(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--openapi-read-integration-demo")
        return await OpenApiOwnerReadDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--openapi-lifecycle-read-demo")
        return await OpenApiLifecycleReadDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--multi-identity-sequence-demo")
        return await MultiIdentitySequenceDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--runtime-evidence-integration-demo")
        return await MultiIdentitySequenceDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token, runtimeEvidence: true);

    if (args.FirstOrDefault() == "--finding-reproduction-demo")
        return await MultiIdentitySequenceDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token, reproduce: true);

    if (args.FirstOrDefault() == "--generate-executable-sequence-demo")
        return await MultiIdentitySequenceDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token, generate: true);

    if (args.FirstOrDefault() == "--controlled-authorization-verification-demo")
        return await MultiIdentitySequenceDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token, generate: true, verification: true);

    if (args.FirstOrDefault() == "--runtime-state-change-verification-demo")
        return await MultiIdentitySequenceDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token, generate: true, verification: true, stateChanges: true);

    if (args.FirstOrDefault() == "--validate-openapi-workflow")
        return await OpenApiWorkflowDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--document-sequence")
        return await DocumentSequenceDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--related-resource-sequence")
        return await RelatedResourceDemo.RunAsync(args.Skip(1).ToArray(), useHttp: false, cancellation.Token);

    if (args.FirstOrDefault() == "--related-resource-http-sequence")
        return await RelatedResourceDemo.RunAsync(args.Skip(1).ToArray(), useHttp: true, cancellation.Token);

    if (args.FirstOrDefault() == "--recorded-write-analysis")
        return await RecordedWriteDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--recorded-delete-analysis")
        return await RecordedDeleteDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--unified-detection-analysis")
        return await UnifiedDetectionDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--replay-artifact-demo")
        return ReplayArtifactDemo.Run(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--replay-artifact-persistence-demo")
        return await ReplayArtifactPersistenceDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--replay-engine-demo")
        return await ReplayEngineDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--replay-workflow-demo")
        return await ReplayWorkflowDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    if (args.FirstOrDefault() == "--replay-comparison-demo")
        return await ReplayEngineDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token, compare: true);

    if (args.FirstOrDefault() == "--evaluate-detection")
        return await DetectionEvaluationDemo.RunAsync(args.Skip(1).ToArray(), cancellation.Token);

    // Composition root alone selects concrete file, transport and presentation adapters.
    IDetectionConfigurationLoader loader = new JsonDetectionConfigurationLoader();
    var configuration = await loader.LoadAsync(configPath, cancellation.Token);
    var services = new ServiceCollection().AddBolaDetection();
    services.AddSingleton<TextWriter>(Console.Out);
    services.AddSingleton<ConsoleReportPresenter>();
    services.AddTransient<DetectionConsoleApplication>();
    using var provider = services.BuildServiceProvider();
    return await provider.GetRequiredService<DetectionConsoleApplication>().RunAsync(configuration, outputPath, cancellation.Token);
}
catch (OperationCanceledException) { Console.Error.WriteLine("Detection cancelled."); return 130; }
catch (ConfigurationValidationException exception)
{
    Console.Error.WriteLine("Configuration validation failed.");
    foreach (var error in exception.Errors)
        Console.Error.WriteLine($"[{error.Code}] {error.Path}: {error.Message}");
    Console.Error.WriteLine("Execution aborted before scenario generation.");
    return 1;
}
catch (Exception ex) when (ex is ArgumentException or IOException or JsonException or InvalidOperationException)
{ Console.Error.WriteLine($"Detection failed ({ex.GetType().Name}); verify configuration and local file permissions."); return 1; }
