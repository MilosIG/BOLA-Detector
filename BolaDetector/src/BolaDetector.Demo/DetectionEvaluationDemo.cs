using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class DetectionEvaluationDemo
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var http = args is ["--authorized-http-lifecycle"];
        var inMemory = http || args is ["--authorized-lifecycle"];
        if (args.Length != 0 && !inMemory)
            throw new ArgumentException("Expected --authorized-lifecycle, --authorized-http-lifecycle, or no option.");

        var dataset = DetectionEvaluationDataset.Create(inMemory, http);
        if (inMemory)
            dataset = await CollectAsync(dataset, LifecycleObservationOrigin.InMemory, cancellationToken);
        if (http)
            dataset = await CollectAsync(dataset, LifecycleObservationOrigin.Http, cancellationToken);

        using var services = new ServiceCollection().AddDetectionEvaluation().BuildServiceProvider();
        var report = services.GetRequiredService<RunDetectionEvaluation>()
            .Execute("bola-evidence-evaluation", dataset, cancellationToken);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(report, options));
        return report.Succeeded ? 0 : 1;
    }

    private static async Task<EvaluationDataset> CollectAsync(EvaluationDataset dataset, LifecycleObservationOrigin origin,
        CancellationToken token)
    {
        var http = origin == LifecycleObservationOrigin.Http;
        var services = new ServiceCollection();
        if (http)
            services.AddLocalHttpRelatedResourceSequences();
        else
            services.AddRelatedResourceSequences();
        using var provider = services.BuildServiceProvider();
        var executor = provider.GetRequiredService<IRelatedResourceSequenceExecutor>();
        var sequence = RelatedResourceDemo.CreateSequence();
        var lifecycle = await TryExecuteAsync(executor, sequence, token);
        var fallback = http ? null : await TryExecuteAsync(executor,
            sequence with { Steps = sequence.Steps.TakeWhile(step => step.Operation != RelatedResourceOperation.Delete).ToImmutableArray() }, token);
        var source = http ? AssessmentSource.AuthorizedHttpLifecycle : AssessmentSource.AuthorizedInMemoryLifecycle;
        return dataset with
        {
            Cases = dataset.Cases.Select(item => item.Source == source
                ? item with { Input = CreateInput(item, origin, item.Category == "cleanup" ? fallback : lifecycle) }
                : item).ToImmutableArray()
        };
    }

    private static async Task<RelatedResourceResult?> TryExecuteAsync(IRelatedResourceSequenceExecutor executor,
        RelatedResourceSequence sequence, CancellationToken token)
    {
        try
        {
            var lifecycle = await executor.ExecuteAsync(sequence, token);
            token.ThrowIfCancellationRequested();
            return lifecycle.Succeeded ? lifecycle : null;
        }
        catch (Exception error) when (error is IOException or TimeoutException or InvalidOperationException)
        {
            return null;
        }
    }

    private static DetectionAssessmentInput? CreateInput(EvaluationCase item, LifecycleObservationOrigin origin,
        RelatedResourceResult? lifecycle)
    {
        if (lifecycle is null)
            return null;
        var operation = item.Category == "cleanup" ? "CleanupDelete"
            : item.Operation == AssessmentOperation.Write ? nameof(RelatedResourceOperation.Update) : nameof(RelatedResourceOperation.Delete);
        var entry = lifecycle.History.SingleOrDefault(step => step.Resource == "attachment" && step.Operation == operation);
        if (entry is null)
            return null;

        var owner = new ConfiguredIdentity("alice", DetectionEvaluationDataset.Owner);
        return item.Operation == AssessmentOperation.Write
            ? new LifecycleWriteAssessmentInput(item.Id, lifecycle, entry.Resource, entry.Order, owner, "org-a",
                DetectionEvaluationDataset.WriteRule, 20, origin, Isolated: true)
            : new LifecycleDeleteAssessmentInput(item.Id, lifecycle, entry.Resource, entry.Order, owner, "org-a",
                DetectionEvaluationDataset.DeleteRule, origin, Isolated: true);
    }
}
