using System.Text.Json.Nodes;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public class RecordedEvidenceArtifactPersistenceTests
{
    private DirectoryInfo directory = null!;
    private ServiceProvider provider = null!;
    private PersistRecordedEvidenceArtifact persistence = null!;

    [SetUp]
    public void SetUp()
    {
        directory = Directory.CreateTempSubdirectory("bola-artifact-tests-");
        provider = new ServiceCollection().AddUnifiedDetectionAnalysis().AddRecordedEvidenceArtifactPersistence().BuildServiceProvider();
        persistence = provider.GetRequiredService<PersistRecordedEvidenceArtifact>();
    }

    [TearDown]
    public void TearDown()
    {
        provider.Dispose();
        directory.Delete(recursive: true);
    }

    [Test]
    public async Task Comparison_ProducesEquivalentEntriesForPersistedAndInMemoryArtifacts()
    {
        var artifact = ReadArtifact();
        var file = Location("comparison.json");
        var replay = provider.GetRequiredService<ReanalyzeRecordedEvidence>();
        var comparison = provider.GetRequiredService<CompareReplayResults>();
        Assert.That((await persistence.SaveAsync(artifact, file)).Succeeded, Is.True);
        var baseline = await File.ReadAllBytesAsync(file);
        var loaded = replay.Execute(await persistence.LoadAsync(file));
        var original = replay.Execute(artifact);
        var report = comparison.CompareBatch([original, loaded]);

        Assert.That(report.Summary.MatchCount, Is.EqualTo(2));
        Assert.That(report.Summary.TotalSubmittedEntryCount, Is.EqualTo(2));
        Assert.That(report.Entries.Select(item => item.Artifact!.Id).Distinct().Single(), Is.EqualTo(artifact.Id));
        Assert.That(report.Entries.Select(item => item.CalculatedVerdict), Is.All.EqualTo(FindingVerdict.ConfirmedViolation));
        Assert.That(report.BySource.Single().Source, Is.EqualTo(AssessmentSource.Synthetic));
        Assert.That(await File.ReadAllBytesAsync(file), Is.EqualTo(baseline));
    }

    [Test]
    public async Task RoundTrip_PreservesTypedEvidenceAndCanonicalBytes()
    {
        var original = ReadArtifact();
        var first = Location("first.json");
        var second = Location("second.json");
        Assert.That((await persistence.SaveAsync(original, first)).Succeeded, Is.True);
        var loaded = await persistence.LoadAsync(first);
        Assert.That(loaded.Succeeded, Is.True, string.Join(", ", loaded.Diagnostics.Select(item => item.Code)));
        var artifact = loaded.Artifact!;
        Assert.That(artifact.Id, Is.EqualTo(original.Id));
        Assert.That(artifact.Source, Is.EqualTo(AssessmentSource.Synthetic));
        Assert.That(artifact.OriginalVerdict, Is.EqualTo(FindingVerdict.ConfirmedViolation));
        Assert.That(artifact.ExpectedAllowed, Is.False);
        Assert.That(artifact.ExecutionId, Is.EqualTo(original.ExecutionId));
        Assert.That(artifact.ScenarioId, Is.Null);
        Assert.That(artifact.Evidence, Is.EqualTo(original.Evidence));
        Assert.That(artifact.Limitations, Is.EqualTo(original.Limitations));
        Assert.That(artifact.Sequence, Is.Null);
        Assert.That((await persistence.SaveAsync(artifact, second)).Succeeded, Is.True);
        Assert.That(await File.ReadAllBytesAsync(second), Is.EqualTo(await File.ReadAllBytesAsync(first)));
        var content = await File.ReadAllTextAsync(first);
        Assert.That(content, Does.Not.Contain("concrete-id").And.Not.Contain("some-user").And.Not.Contain("HasSequence"));
    }

    [Test]
    public async Task ReanalysisAcceptsLoadedArtifactsAndPreservesLoadDiagnostics()
    {
        var original = ReadArtifact();
        var file = Location("original.json");
        var replay = provider.GetRequiredService<ReanalyzeRecordedEvidence>();
        Assert.That((await persistence.SaveAsync(original, file)).Succeeded, Is.True);
        var before = await File.ReadAllBytesAsync(file);

        var loaded = replay.Execute(await persistence.LoadAsync(file));
        var inMemory = replay.Execute(original);
        var missing = replay.Execute(await persistence.LoadAsync(Location("missing.json")));

        Assert.That(loaded.Outcome, Is.EqualTo(ReanalysisOutcome.Calculated));
        Assert.That(loaded.CalculatedVerdict, Is.EqualTo(inMemory.CalculatedVerdict));
        Assert.That(loaded.Artifact!.Id, Is.EqualTo(inMemory.Artifact!.Id));
        Assert.That(loaded.Artifact.Source, Is.EqualTo(AssessmentSource.Synthetic));
        Assert.That(loaded.Artifact.Limitations, Is.EqualTo(inMemory.Artifact.Limitations));
        Assert.That(missing.Outcome, Is.EqualTo(ReanalysisOutcome.InvalidInput));
        Assert.That(missing.CalculatedVerdict, Is.Null);
        Assert.That(missing.Diagnostics.Single().Code, Is.EqualTo("RA_NOT_FOUND"));
        Assert.That(await File.ReadAllBytesAsync(file), Is.EqualTo(before));
    }

    [TestCase("version", "RA_VERSION")]
    [TestCase("identity", "RA_ID")]
    [TestCase("category", "RA_EVIDENCE_CATEGORY")]
    [TestCase("missing-value", "RA_STRUCTURE")]
    [TestCase("wrong-type", "RA_STRUCTURE")]
    [TestCase("unknown", "RA_STRUCTURE")]
    [TestCase("duplicate", "RA_DUPLICATE_PROPERTY")]
    [TestCase("malformed", "RA_JSON")]
    [TestCase("deep", "RA_JSON")]
    public async Task Load_ReturnsStructuredFailureWithoutAnArtifact(string fault, string code)
    {
        var file = Location("artifact.json");
        Assert.That((await persistence.SaveAsync(ReadArtifact(), file)).Succeeded, Is.True);
        var original = await File.ReadAllTextAsync(file);
        var document = JsonNode.Parse(original)!.AsObject();
        switch (fault)
        {
            case "version": document["Version"] = 999; break;
            case "identity": document["ExpectedAllowed"] = true; break;
            case "category": document["Evidence"]!["Category"] = "Unsupported"; break;
            case "missing-value": document.Remove("ScenarioId"); break;
            case "wrong-type": document["Evidence"]!["BodyBytes"] = "17"; break;
            case "unknown": document["Evidence"]!["Unrecognized"] = true; break;
        }
        var changed = fault switch
        {
            "duplicate" => original.Replace("\"Category\": \"Read\"", "\"Category\": \"Read\", \"category\": \"Read\"", StringComparison.Ordinal),
            "malformed" => "{",
            "deep" => new string('[', 33) + "null" + new string(']', 33),
            _ => document.ToJsonString()
        };
        await File.WriteAllTextAsync(file, changed);

        var result = await persistence.LoadAsync(file);
        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.Artifact, Is.Null);
        Assert.That(result.Diagnostics.Single().Code, Is.EqualTo(code));
        Assert.That(result.Diagnostics.Single().Message, Does.Not.Contain(directory.FullName));
    }

    [Test]
    public async Task FileConstraints_RejectInvalidMissingOversizedAndCanceledOperations()
    {
        var artifact = ReadArtifact();
        var file = Location("artifact.json");
        Assert.That((await persistence.SaveAsync(artifact with { Id = "invalid" }, file)).Diagnostics.Single().Code, Is.EqualTo("RA_ID"));
        Assert.That(File.Exists(file), Is.False);
        Assert.That((await persistence.LoadAsync(file)).Diagnostics.Single().Code, Is.EqualTo("RA_NOT_FOUND"));
        Assert.That((await persistence.LoadAsync("https://example.invalid/artifact.json")).Diagnostics.Single().Code, Is.EqualTo("RA_PATH"));
        await File.WriteAllBytesAsync(file, new byte[1024 * 1024 + 1]);
        Assert.That((await persistence.LoadAsync(file)).Diagnostics.Single().Code, Is.EqualTo("RA_LIMIT"));
        Assert.ThrowsAsync<OperationCanceledException>(() => persistence.SaveAsync(artifact, Location("canceled.json"), new CancellationToken(true)));
        Assert.ThrowsAsync<OperationCanceledException>(() => persistence.LoadAsync(file, new CancellationToken(true)));
        Assert.That(directory.GetFiles().Select(item => item.Name), Is.EqualTo(new[] { "artifact.json" }));
    }

    [Test]
    public async Task SavePublishesOnceAndLeavesNoTemporaryFilesForCompetingWriters()
    {
        var artifact = ReadArtifact();
        var file = Location("artifact.json");
        var writes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => persistence.SaveAsync(artifact, file)));
        Assert.That(writes.Count(result => result.Succeeded), Is.EqualTo(1));
        Assert.That(writes.Where(result => !result.Succeeded).Select(result => result.Diagnostics.Single().Code), Is.All.EqualTo("RA_EXISTS"));
        Assert.That((await persistence.LoadAsync(file)).Artifact!.Id, Is.EqualTo(artifact.Id));
        Assert.That(directory.GetFiles().Select(item => item.Name), Is.EqualTo(new[] { "artifact.json" }));
    }

    [Test]
    public async Task SaveRejectsOversizedValidHistoryWithoutPublishingOrLeavingTemporaryFiles()
    {
        var owner = new ConfiguredIdentity("fixture-owner", new(new("00000000-0000-0000-0000-000000000001"),
            new("00000000-0000-0000-0000-000000000002"), "member", ""));
        var identity = new ResourceIdentity(new("00000000-0000-0000-0000-000000000003"), RelatedResourceType.Document);
        var lifecycle = new RelatedResourceResult(new("00000000-0000-0000-0000-000000000004"), owner.Name, "fixture-org", [],
            [new(new("doc", RelatedResourceType.Document), Guid.Empty, identity, false, ResourceCleanupStatus.Completed, null, [])],
            [
                new(1, "doc", "Delete", "Acknowledged"),
                .. Enumerable.Range(2, 6000).Select(order => new RelatedResourceEvent(order, "doc", "Observe", "Unavailable"))
            ], null, false);
        var input = new LifecycleDeleteAssessmentInput("oversized", lifecycle, "doc", 1, owner,
            "fixture-org", new("document", "delete", true, true), LifecycleObservationOrigin.InMemory, true);
        var assessment = provider.GetRequiredService<RunUnifiedDetectionAnalysis>().Execute("fixture", [input]).Assessments.Single();
        var artifact = provider.GetRequiredService<BuildRecordedEvidenceArtifact>().Execute(assessment, lifecycle);
        Assert.That(artifact.Succeeded, Is.True);
        var result = await persistence.SaveAsync(artifact.Artifact!, Location("oversized.json"));
        Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("RA_LIMIT"));
        Assert.That(directory.GetFileSystemInfos(), Is.Empty);
    }

    [Test]
    public async Task Workflow_PreservesOrderedSubmissionsAndIsolatesPersistenceFailures()
    {
        var workflow = provider.GetRequiredService<RunReplayWorkflow>();
        var artifact = ReadArtifact();
        var file = Location("workflow.json");
        var result = await workflow.ExecuteBatchAsync(
        [
            new ReplayWorkflowInput.InMemory(artifact, file),
            new ReplayWorkflowInput.InMemory(artifact, file),
            new ReplayWorkflowInput.Persisted(file),
            new ReplayWorkflowInput.InMemory(artifact with { Version = 999 }, Location("unexpected.json")),
            new ReplayWorkflowInput.InMemory(artifact)
        ]);
        Assert.That(result.Outcome, Is.EqualTo(ReplayWorkflowOutcome.Incomplete));
        Assert.That(result.ConsistencyDiagnostics, Is.Empty);
        Assert.That(result.Comparison.Summary, Is.EqualTo(new ReplayComparisonSummary(5, 3, 0, 0, 2)));
        Assert.That(result.RepeatedIdentities.Single().EntryIndexes, Is.EqualTo(new[] { 0, 2, 4 }));
        Assert.That(result.RepeatedIdentities.Single().Id, Is.EqualTo(artifact.Id));
        Assert.That(System.Text.Json.JsonSerializer.Serialize(result.Entries[0].Comparison),
            Is.EqualTo(System.Text.Json.JsonSerializer.Serialize(result.Entries[4].Comparison)));
        Assert.That(result.Entries[2].Comparison.Artifact!.Id, Is.EqualTo(artifact.Id));
        Assert.That(result.Entries[2].Comparison.Artifact!.Source, Is.EqualTo(artifact.Source));
        Assert.That(result.Entries[2].Comparison.OriginalVerdict, Is.EqualTo(artifact.OriginalVerdict));
        Assert.That(result.Entries[1].Comparison.Diagnostics.Single().Code, Is.EqualTo("RA_EXISTS"));
        Assert.That(result.Entries[3].Comparison.Diagnostics.Single().Code, Is.EqualTo("RA_VERSION"));
        Assert.That(result.Entries[3].Stages[(int)ReplayWorkflowStage.Persistence].Status, Is.EqualTo(ReplayStageStatus.NotExecuted));
        Assert.That(directory.GetFiles().Select(item => item.Name), Is.EqualTo(new[] { "workflow.json" }));
        Assert.That((await workflow.ExecuteBatchAsync([])).Outcome, Is.EqualTo(ReplayWorkflowOutcome.Completed));
    }

    private string Location(string name) => Path.Combine(directory.FullName, name);

    private RecordedEvidenceArtifact ReadArtifact()
    {
        var result = new ScenarioResult("Synthetic", "some-user", "concrete-id", "GET", "/documents/concrete-id", false, new(200, 17, null),
            FindingVerdict.ConfirmedViolation, "Synthetic explanation", "Synthetic evidence").WithReadEvidence(new(true, true, new string('a', 64)));
        var input = new ReadAssessmentInput("synthetic-read", result, AssessmentSource.Synthetic,
            ExecutionId: new("00000000-0000-0000-0000-000000000002"));
        var assessment = provider.GetRequiredService<RunUnifiedDetectionAnalysis>().Execute("fixture", [input]).Assessments.Single();
        return provider.GetRequiredService<BuildRecordedEvidenceArtifact>().Execute(assessment).Artifact!;
    }
}
