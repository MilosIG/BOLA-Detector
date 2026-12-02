using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class ReplayWorkflowDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken token)
    {
        if (args.Length != 0)
            throw new ArgumentException("The replay workflow demonstration takes no arguments.", nameof(args));

        using var provider = new ServiceCollection().AddUnifiedDetectionAnalysis()
            .AddRecordedEvidenceArtifactPersistence().BuildServiceProvider();
        var workflow = provider.GetRequiredService<RunReplayWorkflow>();
        var (assessments, lifecycle) = ReplayEngineDemo.PrepareFixtures(provider.GetRequiredService<RunUnifiedDetectionAnalysis>(), compare: true);
        var read = provider.GetRequiredService<BuildRecordedEvidenceArtifact>()
            .Execute(assessments.Single(item => item.Id == "synthetic-read")).Artifact
            ?? throw new InvalidOperationException("The synthetic Read fixture could not be constructed.");
        ReplayWorkflowInput[] inputs =
        [
            .. assessments.Select(assessment => new ReplayWorkflowInput.PreparedEvidence(assessment,
                assessment.Id == lifecycle.Id ? lifecycle.Lifecycle : null)),
            new ReplayWorkflowInput.InMemory(read with { Id = "invalid-fixture" })
        ];
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        var batch = await workflow.ExecuteBatchAsync(inputs, token);
        var deterministic = JsonSerializer.Serialize(batch, options) ==
            JsonSerializer.Serialize(await workflow.ExecuteBatchAsync(inputs, token), options);

        var directory = Directory.CreateTempSubdirectory("bola-workflow-");
        var artifactPath = Path.Combine(directory.FullName, "artifact.json");
        var malformedPath = Path.Combine(directory.FullName, "malformed.json");
        var versionPath = Path.Combine(directory.FullName, "unsupported.json");
        try
        {
            var prepared = inputs.OfType<ReplayWorkflowInput.PreparedEvidence>().Single(item => item.Assessment.Id == lifecycle.Id);
            var artifact = provider.GetRequiredService<BuildRecordedEvidenceArtifact>().Execute(prepared.Assessment, prepared.Lifecycle).Artifact
                ?? throw new InvalidOperationException("The synthetic lifecycle fixture could not be constructed.");
            var memory = await workflow.ExecuteAsync(new ReplayWorkflowInput.InMemory(artifact), token);
            var roundTrip = await workflow.ExecuteAsync(prepared with { RoundTripPath = artifactPath }, token);
            var persisted = await workflow.ExecuteAsync(new ReplayWorkflowInput.Persisted(artifactPath), token);
            var equivalent = new[] { memory, roundTrip, persisted }.All(result => result.Outcome == ReplayWorkflowOutcome.Completed &&
                JsonSerializer.Serialize(result.Comparison, options) == JsonSerializer.Serialize(memory.Comparison, options));
            await File.WriteAllTextAsync(malformedPath, "{", token);
            var unsupported = JsonNode.Parse(await File.ReadAllTextAsync(artifactPath, token))!.AsObject();
            unsupported["Version"] = 999;
            await File.WriteAllTextAsync(versionPath, unsupported.ToJsonString(), token);
            var failureCases = await workflow.ExecuteBatchAsync(
            [
                new ReplayWorkflowInput.Persisted(malformedPath),
                new ReplayWorkflowInput.Persisted(versionPath),
                new ReplayWorkflowInput.InMemory(read, artifactPath),
                new ReplayWorkflowInput.InMemory(read)
            ], token);

            var expectedFailures = failureCases.Outcome == ReplayWorkflowOutcome.Incomplete &&
                Rejected(failureCases.Entries[0], "RA_JSON", ReplayWorkflowStage.Loading) &&
                Rejected(failureCases.Entries[1], "RA_VERSION", ReplayWorkflowStage.Loading) &&
                Rejected(failureCases.Entries[2], "RA_EXISTS", ReplayWorkflowStage.Persistence) &&
                Status(failureCases.Entries[2], ReplayWorkflowStage.Loading) == ReplayStageStatus.NotExecuted &&
                failureCases.Entries[3].Comparison.Outcome == ReplayComparisonOutcome.Match;

            var expectedBatch = batch.Outcome == ReplayWorkflowOutcome.Incomplete &&
                batch.Comparison.Summary is { TotalSubmittedEntryCount: 9, MatchCount: 6, MismatchCount: 1, UnavailableCount: 1, InvalidInputCount: 1 } &&
                batch.Comparison.Entries.Where(item => item.Outcome == ReplayComparisonOutcome.Match)
                    .Select(item => item.Artifact!.Operation).Distinct().Count() == 3 &&
                batch.Comparison.Entries.Any(item => item is { Outcome: ReplayComparisonOutcome.Match, CalculatedVerdict: FindingVerdict.ConfirmedViolation }) &&
                batch.Comparison.Entries.Any(item => item is { Outcome: ReplayComparisonOutcome.Match, CalculatedVerdict: FindingVerdict.LimitedVerification }) &&
                batch.Comparison.Entries.Single(item => item.Outcome == ReplayComparisonOutcome.Mismatch) is
                { OriginalVerdict: FindingVerdict.ConfirmedViolation, CalculatedVerdict: FindingVerdict.NoViolationObserved } &&
                batch.Comparison.Entries.Single(item => item.Outcome == ReplayComparisonOutcome.Unavailable) is
                { CalculatedVerdict: null, Diagnostics: [{ Code: "RE_INPUT_MISSING" }] } &&
                Rejected(batch.Entries[^1], "RA_ID", ReplayWorkflowStage.Validation);

            var expectedStages = Status(memory.Entries[0], ReplayWorkflowStage.Persistence) == ReplayStageStatus.NotApplicable &&
                Status(persisted.Entries[0], ReplayWorkflowStage.Loading) == ReplayStageStatus.Completed &&
                roundTrip.Entries[0].Stages.All(stage => stage.Status == ReplayStageStatus.Completed) &&
                persisted.Entries[0].Comparison.Artifact?.Sequence?.Steps.Length == 3;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Batch = batch,
                InMemory = memory,
                RoundTrip = roundTrip,
                Persisted = persisted,
                FailureCases = failureCases,
                ExpectedFailures = expectedFailures,
                Deterministic = deterministic,
                PersistedEquivalent = equivalent
            }, options));
            return expectedBatch && expectedFailures && expectedStages && deterministic && equivalent ? 0 : 1;
        }
        finally
        {
            File.Delete(artifactPath);
            File.Delete(malformedPath);
            File.Delete(versionPath);
            directory.Delete();
        }
    }

    private static ReplayStageStatus Status(ReplayWorkflowEntryResult entry, ReplayWorkflowStage stage) => entry.Stages[(int)stage].Status;

    private static bool Rejected(ReplayWorkflowEntryResult entry, string code, ReplayWorkflowStage stage) =>
        entry.Comparison is { Outcome: ReplayComparisonOutcome.InvalidInput, Artifact: null, CalculatedVerdict: null } &&
        entry.Comparison.Diagnostics.Any(item => item.Code == code) && Status(entry, stage) == ReplayStageStatus.Failed &&
        Status(entry, ReplayWorkflowStage.Reanalysis) == ReplayStageStatus.NotExecuted &&
        Status(entry, ReplayWorkflowStage.Comparison) == ReplayStageStatus.NotExecuted;
}
