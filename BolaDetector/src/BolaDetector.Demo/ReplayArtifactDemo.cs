using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class ReplayArtifactDemo
{
    internal static int Run(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length != 0)
            throw new ArgumentException("The artifact demonstration takes no arguments.", nameof(args));
        cancellationToken.ThrowIfCancellationRequested();

        using var provider = new ServiceCollection().AddUnifiedDetectionAnalysis().AddRecordedEvidenceArtifacts().BuildServiceProvider();
        var report = provider.GetRequiredService<RunUnifiedDetectionAnalysis>().Execute("artifact-demo", Fixtures());
        var builder = provider.GetRequiredService<BuildRecordedEvidenceArtifact>();
        var results = report.Assessments.Select(assessment => builder.Execute(assessment)).ToArray();
        var rejected = builder.Execute(report.Assessments[0], version: 999);

        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type =>
        {
            if (type.Type == typeof(ArtifactEvidence))
                type.PolymorphismOptions = new JsonPolymorphismOptions
                {
                    TypeDiscriminatorPropertyName = "Category",
                    DerivedTypes =
                    {
                        new(typeof(ArtifactReadEvidence), "Read"),
                        new(typeof(ArtifactWriteEvidence), "Write"),
                        new(typeof(ArtifactDeleteEvidence), "Delete")
                    }
                };
        });
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            TypeInfoResolver = resolver,
            Converters = { new JsonStringEnumConverter() }
        };
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Fixture = "Synthetic and prepared recorded examples",
            Results = results,
            UnsupportedVersion = rejected
        }, options));
        return results.All(result => result.Succeeded) && rejected.Diagnostics is [{ Code: "RA_VERSION" }] ? 0 : 1;
    }

    internal static DetectionAssessmentInput[] Fixtures()
    {
        var fixtures = UnifiedDetectionDemo.Fixtures().ToDictionary(item => item.Id, StringComparer.Ordinal);
        var recorded = (DeleteAssessmentInput)fixtures["permitted-delete"];
        return [fixtures["synthetic-read"], fixtures["permitted-write"], recorded with { Synthetic = false }, fixtures["delete-missing-baseline"]];
    }
}
