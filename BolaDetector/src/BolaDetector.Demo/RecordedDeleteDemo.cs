using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class RecordedDeleteDemo
{
    private static readonly Guid Organization = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly TestIdentity Owner = new(Guid.Parse("00000000-0000-0000-0000-000000000002"), Organization, "member", "");
    private static readonly TestIdentity Other = Owner with { Id = Guid.Parse("00000000-0000-0000-0000-000000000003") };
    private static readonly AccessRule Rule = new("attachment", "delete", true, true);

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var collect = args is ["--authorized-lifecycle"];
        if (args.Length != 0 && !collect)
            throw new ArgumentException("Expected no additional argument or --authorized-lifecycle.");

        var registrations = new ServiceCollection().AddRecordedDeleteAnalysis();
        if (collect)
            registrations.AddRelatedResourceSequences();
        using var services = registrations.BuildServiceProvider();
        var evaluator = services.GetRequiredService<EvaluateRecordedDelete>();
        var examples = Examples(evaluator).ToList();
        if (collect)
        {
            var executor = services.GetRequiredService<IRelatedResourceSequenceExecutor>();
            var lifecycle = await executor.ExecuteAsync(RelatedResourceDemo.CreateSequence(), cancellationToken);
            if (!lifecycle.Succeeded)
                return lifecycle.Cancelled ? 130 : 1;
            var entry = lifecycle.History.Single(item => item.Resource == "attachment" &&
                item.Operation == nameof(RelatedResourceOperation.Delete));
            var assessment = evaluator.FromLifecycle(lifecycle, entry.Resource, entry.Order, new("alice", Owner), "org-a",
                Rule, DeleteEvidenceSource.AuthorizedInMemoryLifecycle, isolated: true);
            examples.Add(("authorized-lifecycle", assessment));
            if (assessment.Finding.Verdict != FindingVerdict.NoViolationObserved)
                return 1;
        }

        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(examples.Select(item => new { Case = item.Name, item.Assessment }), options));
        return 0;
    }

    private static IEnumerable<(string Name, RecordedDeleteAssessment Assessment)> Examples(EvaluateRecordedDelete evaluator)
    {
        var scope = new WriteObservationScope(Guid.Parse("00000000-0000-0000-0000-000000000004"), "sample-attachment",
            new TestResource("sample-id", Owner.Id, Organization, "attachment"), "sample-parent");
        var present = new ScopedDeleteObservation(scope, 1, ResourceAvailability.Present,
            DeleteObservationAuthority.IndependentAuthorizedObserver);
        var absent = present with { Order = 3, Availability = ResourceAvailability.Absent };
        var stillPresent = present with { Order = 3 };
        var allowed = new RecordedDeleteOperation(scope, Owner, Rule, 2, 204, Isolated: true);
        var denied = allowed with { Actor = Other };
        var rejected = denied with { StatusCode = 403 };

        yield return ("permitted-absence", evaluator.FromObservations(allowed, present, absent, synthetic: true));
        yield return ("prohibited-absence", evaluator.FromObservations(denied, present, absent, synthetic: true));
        yield return ("absence-despite-rejection", evaluator.FromObservations(rejected, present, absent, synthetic: true));
        yield return ("present-despite-success", evaluator.FromObservations(denied, present, stillPresent, synthetic: true));
        yield return ("present-after-rejection", evaluator.FromObservations(rejected, present, stillPresent, synthetic: true));
        yield return ("missing-baseline", evaluator.FromObservations(denied, null, absent, synthetic: true));
        yield return ("missing-result", evaluator.FromObservations(denied, present, null, synthetic: true));
        yield return ("already-absent", evaluator.FromObservations(denied, absent with { Order = 1 }, absent, synthetic: true));
        yield return ("scope-mismatch", evaluator.FromObservations(denied, present,
            absent with { Scope = scope with { ParentId = "other-parent" } }, synthetic: true));
        yield return ("unattributed-absence", evaluator.FromObservations(denied with { Isolated = false }, present, absent, synthetic: true));
        yield return ("unavailable-result", evaluator.FromObservations(denied, present,
            absent with { Availability = ResourceAvailability.Unavailable }, synthetic: true));
    }
}
