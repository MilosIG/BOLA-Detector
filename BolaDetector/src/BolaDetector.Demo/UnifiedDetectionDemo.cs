using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class UnifiedDetectionDemo
{
    private static readonly Guid Organization = new("00000000-0000-0000-0000-000000000001");
    private static readonly TestIdentity Owner = new(new("00000000-0000-0000-0000-000000000002"), Organization, "member", "");
    private static readonly TestIdentity Other = Owner with { Id = new("00000000-0000-0000-0000-000000000003") };
    private static readonly AccessRule WriteRule = new("attachment", "write", true, true);
    private static readonly AccessRule DeleteRule = WriteRule with { Action = "delete" };

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var collect = args is ["--authorized-lifecycle"];
        if (args.Length != 0 && !collect)
            throw new ArgumentException("Expected no additional argument or --authorized-lifecycle.");

        var registrations = new ServiceCollection().AddUnifiedDetectionAnalysis();
        if (collect)
            registrations.AddRelatedResourceSequences();
        using var provider = registrations.BuildServiceProvider();

        cancellationToken.ThrowIfCancellationRequested();
        var cases = Fixtures().ToList();
        if (collect)
        {
            var executor = provider.GetRequiredService<IRelatedResourceSequenceExecutor>();
            var lifecycle = await executor.ExecuteAsync(RelatedResourceDemo.CreateSequence(), cancellationToken);
            if (!lifecycle.Succeeded)
                return lifecycle.Cancelled ? 130 : 1;

            var update = lifecycle.History.Single(entry => entry.Operation == nameof(RelatedResourceOperation.Update));
            var delete = lifecycle.History.Single(entry => entry.Resource == update.Resource &&
                entry.Operation == nameof(RelatedResourceOperation.Delete));
            var owner = new ConfiguredIdentity("alice", Owner);
            cases.Add(new LifecycleWriteAssessmentInput("authorized-write", lifecycle, update.Resource, update.Order, owner,
                "org-a", WriteRule, 20, LifecycleObservationOrigin.InMemory, Isolated: true));
            cases.Add(new LifecycleDeleteAssessmentInput("authorized-delete", lifecycle, delete.Resource, delete.Order, owner,
                "org-a", DeleteRule, LifecycleObservationOrigin.InMemory, Isolated: true));
        }

        var report = provider.GetRequiredService<RunUnifiedDetectionAnalysis>().Execute("unified-demo", cases);
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };
        Console.WriteLine(JsonSerializer.Serialize(report, options));
        return 0;
    }

    internal static IEnumerable<DetectionAssessmentInput> Fixtures()
    {
        var finding = FindingAnalyzer.AnalyzeRead(true, 200, true, true, null, null);
        yield return new ReadAssessmentInput("synthetic-read", new ScenarioResult("Owner read", "owner", "doc-example",
            "GET", "/documents/doc-example", true, new(200, 0, null), finding.Verdict, finding.Explanation, finding.Evidence)
            .WithReadEvidence(new(true, true, null)),
            AssessmentSource.Synthetic);

        var scope = new WriteObservationScope(new("00000000-0000-0000-0000-000000000004"), "attachment",
            new TestResource("attachment-example", Owner.Id, Organization, "attachment"), "doc-example");
        var before = new ScopedWriteObservation(scope, 1, new(scope.Resource.Id, """{"value":10}""", true));
        var after = new ScopedWriteObservation(scope, 3, new(scope.Resource.Id, """{"value":20}""", true));
        var write = new RecordedWriteOperation(scope, Owner, WriteRule, 2, 204, true);
        yield return new WriteAssessmentInput("permitted-write", write, before, after, "value", "20", Synthetic: true);
        yield return new WriteAssessmentInput("prohibited-write", write with { Actor = Other }, before, after,
            "value", "20", Synthetic: true);
        yield return new WriteAssessmentInput("unattributed-write", write with { Isolated = false }, before, after,
            "value", "20", Synthetic: true);

        var present = new ScopedDeleteObservation(scope, 1, ResourceAvailability.Present,
            DeleteObservationAuthority.IndependentAuthorizedObserver);
        var absent = present with { Order = 3, Availability = ResourceAvailability.Absent };
        var delete = new RecordedDeleteOperation(scope, Owner, DeleteRule, 2, 204, true);
        yield return new DeleteAssessmentInput("permitted-delete", delete, present, absent, Synthetic: true);
        yield return new DeleteAssessmentInput("prohibited-delete", delete with { Actor = Other }, present, absent, Synthetic: true);
        yield return new DeleteAssessmentInput("delete-acknowledgement", delete with { Actor = Other }, present,
            present with { Order = 3 }, Synthetic: true);
        yield return new DeleteAssessmentInput("delete-missing-baseline", delete, null, absent, Synthetic: true);
    }
}
