using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class ReplayArtifactPersistenceDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken token)
    {
        if (args.Length != 0)
            throw new ArgumentException("The persistence demonstration takes no arguments.", nameof(args));
        token.ThrowIfCancellationRequested();

        using var provider = new ServiceCollection().AddUnifiedDetectionAnalysis().AddRecordedEvidenceArtifactPersistence().BuildServiceProvider();
        var analysis = provider.GetRequiredService<RunUnifiedDetectionAnalysis>();
        var builder = provider.GetRequiredService<BuildRecordedEvidenceArtifact>();
        var persistence = provider.GetRequiredService<PersistRecordedEvidenceArtifact>();
        var fixtures = Fixtures();
        var lifecycle = fixtures.OfType<LifecycleDeleteAssessmentInput>().Single();
        var report = analysis.Execute("artifact-persistence-demo", fixtures);
        var directory = Directory.CreateTempSubdirectory("bola-artifact-");
        try
        {
            var roundTrips = new List<RoundTrip>();
            var rejections = new List<Rejection>();
            string? example = null;
            foreach (var assessment in report.Assessments)
            {
                var built = builder.Execute(assessment, assessment.Id == lifecycle.Id ? lifecycle.Lifecycle : null);
                var path = Path.Combine(directory.FullName, assessment.Id + ".json");
                var copy = Path.Combine(directory.FullName, assessment.Id + "-copy.json");
                var artifact = built.Artifact;
                if (artifact is null)
                {
                    roundTrips.Add(new(assessment.Id, assessment.Operation, assessment.Source, assessment.Finding.Verdict, false, false, false, built.Diagnostics));
                    continue;
                }

                var saved = await persistence.SaveAsync(artifact, path, token);
                var loaded = saved.Succeeded ? await persistence.LoadAsync(path, token) : new(null, saved.Diagnostics);
                var value = loaded.Artifact;
                var preserved = loaded.Succeeded && value!.Id == artifact.Id && value.OriginalVerdict == artifact.OriginalVerdict &&
                    value.Source == artifact.Source && value.ExpectedAllowed == artifact.ExpectedAllowed &&
                    value.Limitations.SequenceEqual(artifact.Limitations) && value.HasSequence == artifact.HasSequence;
                var serializedAgain = loaded.Succeeded ? await persistence.SaveAsync(value!, copy, token) : new(loaded.Diagnostics);
                var deterministic = serializedAgain.Succeeded && (await File.ReadAllBytesAsync(path, token))
                    .SequenceEqual(await File.ReadAllBytesAsync(copy, token));
                if (saved.Succeeded)
                    example ??= await File.ReadAllTextAsync(path, token);
                roundTrips.Add(new(assessment.Id, assessment.Operation, assessment.Source, assessment.Finding.Verdict,
                    preserved, deterministic, value?.HasSequence == true, [.. loaded.Diagnostics, .. serializedAgain.Diagnostics.Distinct().Except(loaded.Diagnostics)]));
            }

            if (example is not null)
            {
                var version = JsonNode.Parse(example)!.AsObject();
                version["Version"] = 999;
                await RejectAsync("unsupported-version", version.ToJsonString(), "RA_VERSION");
                var changed = JsonNode.Parse(example)!.AsObject();
                changed["ExpectedAllowed"] = false;
                await RejectAsync("modified-content", changed.ToJsonString(), "RA_ID");
                await RejectAsync("malformed-json", "{", "RA_JSON");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Fixtures = "Synthetic assessments and prepared recorded lifecycle evidence",
                RoundTrips = roundTrips,
                Rejections = rejections
            }, new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } }));
            return roundTrips.All(result => result.Preserved && result.Deterministic) &&
                rejections.Count == 3 && rejections.All(result => result.RejectedAsExpected) ? 0 : 1;

            async Task RejectAsync(string name, string content, string code)
            {
                var path = Path.Combine(directory.FullName, name + ".json");
                await File.WriteAllTextAsync(path, content, token);
                var result = await persistence.LoadAsync(path, token);
                rejections.Add(new(name, result.Artifact is null && result.Diagnostics.Any(item => item.Code == code),
                    [.. result.Diagnostics.Select(item => item.Code)]));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static DetectionAssessmentInput[] Fixtures()
    {
        var fixtures = ReplayArtifactDemo.Fixtures();
        var read = (ReadAssessmentInput)fixtures[0];
        var confirmed = read with
        {
            Id = "synthetic-confirmed",
            Result = read.Result with { ExpectedAllowed = false, Verdict = FindingVerdict.ConfirmedViolation }
        };
        return [.. fixtures, confirmed, PreparedLifecycle()];
    }

    private static LifecycleDeleteAssessmentInput PreparedLifecycle()
    {
        var execution = new Guid("00000000-0000-0000-0000-000000000010");
        var resource = new ResourceIdentity(new("00000000-0000-0000-0000-000000000011"), RelatedResourceType.Document);
        var owner = new ConfiguredIdentity("fixture-owner", new(new("00000000-0000-0000-0000-000000000012"),
            new("00000000-0000-0000-0000-000000000013"), "member", ""));
        var state = new ResourceState(resource, owner.Name, "fixture-org", null, 7);
        var before = new RelatedResourceSnapshot(1, resource, null, 7, new(ResourceAvailability.Present, state), ResourceComparison.Initial);
        var after = new RelatedResourceSnapshot(3, resource, null, 7, new(ResourceAvailability.Absent), ResourceComparison.Absent);
        var lifecycle = new RelatedResourceResult(execution, owner.Name, "fixture-org", [],
            [new(new("document", RelatedResourceType.Document), Guid.Empty, resource, false, ResourceCleanupStatus.Completed, after, [before, after])],
            [new(1, "document", "Observe", "Succeeded"), new(2, "document", "Delete", "Acknowledged"), new(3, "document", "VerifyAbsent", "Succeeded")],
            null, false);
        return new("prepared-lifecycle", lifecycle, "document", 2, owner, "fixture-org", new("document", "delete", true, true),
            LifecycleObservationOrigin.InMemory, true);
    }

    private sealed record RoundTrip(string Assessment, AssessmentOperation Operation, AssessmentSource Source, FindingVerdict Verdict,
        bool Preserved, bool Deterministic, bool HasSequence, IReadOnlyList<ArtifactDiagnostic> Diagnostics);
    private sealed record Rejection(string Fixture, bool RejectedAsExpected, IReadOnlyList<string> DiagnosticCodes);
}
