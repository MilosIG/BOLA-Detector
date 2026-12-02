using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class ReplayEngineDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken token, bool compare = false)
    {
        if (args.Length != 0)
            throw new ArgumentException("The reanalysis demonstration takes no arguments.", nameof(args));
        token.ThrowIfCancellationRequested();

        using var provider = new ServiceCollection().AddUnifiedDetectionAnalysis().AddRecordedEvidenceArtifactPersistence().BuildServiceProvider();
        var analysis = provider.GetRequiredService<RunUnifiedDetectionAnalysis>();
        var builder = provider.GetRequiredService<BuildRecordedEvidenceArtifact>();
        var reanalysis = provider.GetRequiredService<ReanalyzeRecordedEvidence>();
        var persistence = provider.GetRequiredService<PersistRecordedEvidenceArtifact>();
        var (assessments, lifecycle) = PrepareFixtures(analysis, compare);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        var built = assessments.ToDictionary(assessment => assessment.Id,
            assessment => builder.Execute(assessment, assessment.Id == lifecycle.Id ? lifecycle.Lifecycle : null), StringComparer.Ordinal);
        var byId = AnalyzeArtifacts();
        var results = assessments.Select(assessment => byId[assessment.Id]).ToArray();
        var independent = AnalyzeArtifacts();
        var deterministic = JsonSerializer.Serialize(results, options) ==
            JsonSerializer.Serialize(assessments.Select(assessment => independent[assessment.Id]), options);

        var persisted = await RoundTripAsync(built[lifecycle.Id], persistence, reanalysis, token);
        var read = built["synthetic-read"];
        var invalidInput = read.Artifact is { } first
            ? reanalysis.Execute(first with { Id = "invalid-fixture" }, token)
            : reanalysis.Execute(read, token);
        var persistedEquivalent = persisted.Outcome == ReanalysisOutcome.Calculated &&
            JsonSerializer.Serialize(persisted, options) == JsonSerializer.Serialize(byId[lifecycle.Id], options);

        if (compare)
        {
            var comparison = provider.GetRequiredService<CompareReplayResults>();
            var batch = comparison.CompareBatch([.. results, invalidInput]);
            var repeated = comparison.CompareBatch([.. assessments.Select(assessment => independent[assessment.Id]), invalidInput]);
            var comparisonDeterministic = JsonSerializer.Serialize(batch, options) == JsonSerializer.Serialize(repeated, options);
            var persistedComparison = comparison.Compare(persisted);
            var comparisonEquivalent = persistedEquivalent && JsonSerializer.Serialize(persistedComparison, options) ==
                JsonSerializer.Serialize(comparison.Compare(byId[lifecycle.Id]), options);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Fixture = "Synthetic assessments and prepared recorded evidence, including an intentional synthetic mismatch",
                Batch = batch,
                Persisted = persistedComparison,
                Deterministic = comparisonDeterministic,
                PersistedEquivalent = comparisonEquivalent
            }, options));
            return comparisonDeterministic && comparisonEquivalent &&
                batch.Summary is { TotalSubmittedEntryCount: 9, MatchCount: 6, MismatchCount: 1, UnavailableCount: 1, InvalidInputCount: 1 } &&
                batch.Entries.Single(entry => entry.Outcome == ReplayComparisonOutcome.Mismatch) is
                {
                    Artifact: { AssessmentId: "synthetic-intentional-mismatch", Source: AssessmentSource.Synthetic },
                    OriginalVerdict: FindingVerdict.ConfirmedViolation, CalculatedVerdict: FindingVerdict.NoViolationObserved
                } &&
                batch.Entries.Single(entry => entry.Outcome == ReplayComparisonOutcome.Unavailable).Diagnostics is [{ Code: "RE_INPUT_MISSING" }] &&
                batch.Entries[^1].Diagnostics is [{ Code: "RA_ID" }] ? 0 : 1;
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Fixture = "Synthetic assessments and prepared recorded evidence",
            Results = results,
            Persisted = persisted,
            Invalid = invalidInput,
            Deterministic = deterministic,
            PersistedEquivalent = persistedEquivalent
        }, options));
        return deterministic && persistedEquivalent && results.Select(item => item.CalculatedVerdict).SequenceEqual(new FindingVerdict?[]
        {
            FindingVerdict.NoViolationObserved, FindingVerdict.NoViolationObserved, FindingVerdict.NoViolationObserved,
            FindingVerdict.LimitedVerification, FindingVerdict.ConfirmedViolation, FindingVerdict.NoViolationObserved, null
        }) && byId["legacy-read"].Outcome == ReanalysisOutcome.Unavailable && byId["legacy-read"].Diagnostics is [{ Code: "RE_INPUT_MISSING" }] &&
            invalidInput.Outcome == ReanalysisOutcome.InvalidInput && invalidInput.Diagnostics is [{ Code: "RA_ID" }] ? 0 : 1;

        Dictionary<string, RecordedEvidenceReanalysis> AnalyzeArtifacts() =>
            built.ToDictionary(pair => pair.Key, pair => reanalysis.Execute(pair.Value, token), StringComparer.Ordinal);
    }

    internal static (ImmutableArray<UnifiedAssessment> Assessments, LifecycleDeleteAssessmentInput Lifecycle)
        PrepareFixtures(RunUnifiedDetectionAnalysis analysis, bool compare)
    {
        var fixtures = ReplayArtifactPersistenceDemo.Fixtures();
        var legacy = new ReadAssessmentInput("legacy-read", new("Prepared read", "fixture-user", "fixture-id", "GET",
            "/documents/fixture-id", true, new(200, 17, null), FindingVerdict.NoViolationObserved,
            "Historical assessment", "Typed comparison is absent."), AssessmentSource.Synthetic);
        var lifecycle = fixtures.OfType<LifecycleDeleteAssessmentInput>().Single();
        var inputs = fixtures.Append(legacy);
        if (compare)
        {
            var readFixture = (ReadAssessmentInput)fixtures[0];
            inputs = inputs.Append(readFixture with
            {
                Id = "synthetic-intentional-mismatch",
                Result = readFixture.Result with { Verdict = FindingVerdict.ConfirmedViolation }
            });
        }
        return (analysis.Execute("reanalysis-demo", inputs).Assessments, lifecycle);
    }

    private static async Task<RecordedEvidenceReanalysis> RoundTripAsync(RecordedEvidenceArtifactResult built,
        PersistRecordedEvidenceArtifact persistence, ReanalyzeRecordedEvidence reanalysis, CancellationToken token)
    {
        if (built.Artifact is not { } artifact)
            return reanalysis.Execute(built, token);
        var directory = Directory.CreateTempSubdirectory("bola-reanalysis-");
        try
        {
            var path = Path.Combine(directory.FullName, "recorded.json");
            var saved = await persistence.SaveAsync(artifact, path, token);
            return reanalysis.Execute(saved.Succeeded
                ? await persistence.LoadAsync(path, token)
                : new RecordedEvidenceArtifactResult(null, saved.Diagnostics), token);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
