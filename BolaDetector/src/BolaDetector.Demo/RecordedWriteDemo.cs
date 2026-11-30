using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class RecordedWriteDemo
{
    private static readonly Guid Organization = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly TestIdentity Owner = new(Guid.Parse("00000000-0000-0000-0000-000000000002"), Organization, "member", "");
    private static readonly TestIdentity Other = Owner with { Id = Guid.Parse("00000000-0000-0000-0000-000000000003") };
    private static readonly AccessRule Rule = new("attachment", "write", RequireOwner: true, RequireSameOrganization: true);

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var collect = args is ["--authorized-lifecycle"];
        if (args.Length != 0 && !collect)
            throw new ArgumentException("Expected no additional argument or --authorized-lifecycle.");

        var registrations = new ServiceCollection().AddRecordedWriteAnalysis();
        if (collect)
            registrations.AddRelatedResourceSequences();
        using var services = registrations.BuildServiceProvider();
        var evaluator = services.GetRequiredService<EvaluateRecordedWrite>();
        var assessments = SyntheticExamples(evaluator).ToList();

        if (collect)
        {
            var executor = services.GetRequiredService<IRelatedResourceSequenceExecutor>();
            var lifecycle = await executor.ExecuteAsync(RelatedResourceDemo.CreateSequence(), cancellationToken);
            if (!lifecycle.Succeeded)
                return lifecycle.Cancelled ? 130 : 1;
            var update = lifecycle.History.Single(entry => entry.Operation == nameof(RelatedResourceOperation.Update));
            var assessment = evaluator.FromLifecycle(lifecycle, update.Resource, update.Order, new("alice", Owner),
                "org-a", Rule, intendedValue: 20, isolated: true);
            assessments.Add(("authorized-lifecycle", assessment));
        }

        var result = assessments.Select(item => new { Case = item.Name, item.Assessment });
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return 0;
    }

    private static IEnumerable<(string Name, RecordedWriteAssessment Assessment)> SyntheticExamples(EvaluateRecordedWrite evaluator)
    {
        var scope = new WriteObservationScope(Guid.Parse("00000000-0000-0000-0000-000000000004"), "sample-attachment",
            new TestResource("sample-id", Owner.Id, Organization, "attachment"), "sample-parent");
        var baseline = new ScopedWriteObservation(scope, 1, new ResourceSnapshot(scope.Resource.Id, """{"value":10}""", true));
        var changed = new ScopedWriteObservation(scope, 3, new ResourceSnapshot(scope.Resource.Id, """{"value":20}""", true));
        var unchanged = baseline with { Order = 3 };
        var permitted = new RecordedWriteOperation(scope, Owner, Rule, 2, 204, Isolated: true);
        var prohibited = permitted with { Actor = Other, StatusCode = 403 };

        yield return ("permitted-modification", evaluator.FromSnapshots(permitted, baseline, changed, "value", "20", synthetic: true));
        yield return ("prohibited-modification", evaluator.FromSnapshots(prohibited, baseline, changed, "value", "20", synthetic: true));
        yield return ("unattributed-modification", evaluator.FromSnapshots(prohibited with { Isolated = false },
            baseline, changed, "value", "20", synthetic: true));
        yield return ("missing-after", evaluator.FromSnapshots(permitted, baseline, null, "value", "20", synthetic: true));
        yield return ("unchanged-after-rejection", evaluator.FromSnapshots(prohibited, baseline, unchanged, "value", "20", synthetic: true));
        yield return ("acknowledged-without-change", evaluator.FromSnapshots(prohibited with { StatusCode = 204 },
            baseline, unchanged, "value", "20", synthetic: true));
    }
}
