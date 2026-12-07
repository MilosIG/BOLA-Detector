using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
namespace BolaDetector.IntegrationTests;

public class JsonReportTests
{
    [Test]
    public async Task Replay_FromPersistedReadReport_UsesTracedEvidenceAndRejectsConflictingReferences()
    {
        var directory = Directory.CreateTempSubdirectory("bola-report-replay-");
        try
        {
            var path = Path.Combine(directory.FullName, "report.json");
            var artifactPath = Path.Combine(directory.FullName, "artifact.json");
            var actor = new ReadSequenceActor("bob", Guid.NewGuid(), Guid.NewGuid());
            var owner = new ReadSequenceActor("alice", Guid.NewGuid(), actor.OrganizationId);
            var rule = new AccessRule("document", "read", true, true);
            var trace = new DetectionExecutionTrace(Guid.NewGuid(), Guid.NewGuid(), ExecutionStatus.Completed, null,
                new("read", "GET", "/documents/{id}"), new("fixture", owner.Id, owner.OrganizationId, "document"),
                actor, owner, rule, new(true, true, new string('a', 64)));
            var finding = new VulnerabilityFinding(Guid.NewGuid(), trace.ExecutionId, FindingVerdict.ConfirmedViolation, "Fixture finding");
            var row = new ScenarioResult("Read", actor.Name, "fixture", "GET", "/documents/fixture", false,
                new(200, 10, null), finding.Verdict, finding.Description, "Redacted")
            { ExecutionTrace = trace with { Finding = finding } };
            await new JsonDetectionReportWriter().WriteAsync(new(DateTimeOffset.UnixEpoch, [row]), path, default);
            var loaded = (await JsonDetectionReportReader.ReadAsync(path, default)).Results.Single();
            using var provider = new ServiceCollection().AddUnifiedDetectionAnalysis()
                .AddRecordedEvidenceArtifactPersistence().BuildServiceProvider();
            var analysis = provider.GetRequiredService<RunUnifiedDetectionAnalysis>();
            var input = new ReadAssessmentInput("fixture-read", loaded, AssessmentSource.Recorded);
            var prepared = analysis.Execute("report", [input]).Assessments.Single();
            var replay = await provider.GetRequiredService<RunReplayWorkflow>()
                .ExecuteAsync(new ReplayWorkflowInput.PreparedEvidence(prepared, RoundTripPath: artifactPath));
            var comparison = replay.Comparison.Entries.Single();

            Assert.Multiple(() =>
            {
                Assert.That(prepared.Read!.ExecutionTrace!.Finding!.Id, Is.EqualTo(finding.Id));
                Assert.That(replay.Outcome, Is.EqualTo(ReplayWorkflowOutcome.Completed));
                Assert.That(comparison.Artifact!.ExecutionId, Is.EqualTo(trace.ExecutionId));
                Assert.That(comparison.Artifact.ScenarioId, Is.EqualTo(trace.ScenarioId));
                Assert.That(comparison.Artifact.Source, Is.EqualTo(AssessmentSource.Recorded));
                Assert.That(comparison.Artifact.ResourceType, Is.EqualTo("document"));
                Assert.That(comparison.Artifact.Rule, Is.EqualTo(rule));
                Assert.That(comparison.OriginalVerdict, Is.EqualTo(finding.Verdict));
                Assert.That(comparison.CalculatedVerdict, Is.EqualTo(FindingVerdict.ConfirmedViolation));
                Assert.That(() => analysis.Execute("report", [input with { ExecutionId = Guid.NewGuid() }]),
                    Throws.TypeOf<ArgumentException>());
            });
        }
        finally { directory.Delete(true); }
    }

    [Test]
    public async Task ReportWriterCreatesDirectoriesAndPreservesPublicEvidence()
    {
        var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "report-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "nested", "report.json");
        try
        {
            var report = new DetectionReport(DateTimeOffset.UnixEpoch,
                [new("Bob reading Alice resource", "bob", "doc-1", "GET", "/fixture/doc-1", false,
                    new(200, 10, null), FindingVerdict.ConfirmedViolation, "Protected data matched.", "SHA-256=fixture")]);
            IDetectionReportWriter writer = new JsonDetectionReportWriter();
            await writer.WriteAsync(report, path, default);
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            var result = json.RootElement.GetProperty("Results")[0];
            Assert.That(result.GetProperty("Verdict").GetString(), Is.EqualTo("ConfirmedViolation"));
            Assert.That(result.GetProperty("Response").GetProperty("StatusCode").GetInt32(), Is.EqualTo(200));
            Assert.That(result.GetProperty("Evidence").GetString(), Is.EqualTo("SHA-256=fixture"));
            Assert.That(result.TryGetProperty("Body", out _), Is.False);
            var loaded = await JsonDetectionReportReader.ReadAsync(path, default);
            Assert.That(loaded.Results[0].Verdict, Is.EqualTo(FindingVerdict.ConfirmedViolation));
            Assert.That(loaded.Results[0].ExecutionTrace, Is.Null);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
