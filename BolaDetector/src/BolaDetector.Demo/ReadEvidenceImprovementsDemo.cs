using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class ReadEvidenceImprovementsDemo
{
    internal static int Run(string[] args, CancellationToken token)
    {
        if (args.Length != 0)
            throw new ArgumentException("The offline Read evidence demonstration takes no arguments.");

        using var provider = new ServiceCollection().AddBolaDetection().BuildServiceProvider();
        var verifier = provider.GetRequiredService<IReadEvidenceVerifier>();
        var owner = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var organization = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var configuration = ValidatedDetectionConfiguration.Create(new DetectionConfiguration
        {
            Identities = [new("fixture-owner", new(owner, organization, "member", "env:OFFLINE_FIXTURE_OWNER"))],
            Resources = [new("fixture", owner, organization, "document")],
            Rules = [new("document", "read", true, true)],
            Operations = [new(new("fixtureRead", "GET", "/fixture/{id}"), "document", "read")],
            ProtectedProperties = ["profile", "title"]
        });
        const string baseline = """{"id":"fixture","profile":{"value":[1,true,null],"nested":{"a":"x","b":2}},"title":"synthetic"}""";
        var fixtures = new[]
        {
            new Fixture("EquivalentNested", """{ "title":"synthetic","profile":{"nested":{"b":2e0,"a":"x"},"value":[1.0,true,null]},"id":"fixture"}""",
                true, true, ReadEvidenceCompleteness.Complete, ReadFieldComparison.Equal),
            new Fixture("ChangedValue", """{"id":"fixture","profile":{"value":[9,true,null],"nested":{"a":"x","b":2}},"title":"synthetic"}""",
                false, true, ReadEvidenceCompleteness.Complete, ReadFieldComparison.Different),
            new Fixture("ArrayOrder", """{"id":"fixture","profile":{"value":[true,1,null],"nested":{"a":"x","b":2}},"title":"synthetic"}""",
                false, true, ReadEvidenceCompleteness.Complete, ReadFieldComparison.Different),
            new Fixture("MissingAndNull", """{"id":"fixture","title":null}""",
                false, true, ReadEvidenceCompleteness.Absent, ReadFieldComparison.Unavailable),
            new Fixture("Partial", """{"id":"fixture","title":"synthetic"}""",
                false, true, ReadEvidenceCompleteness.Partial, ReadFieldComparison.Unavailable),
            new Fixture("DifferentType", """{"id":"fixture","profile":{"value":["1",true,null],"nested":{"a":"x","b":2}},"title":"synthetic"}""",
                false, true, ReadEvidenceCompleteness.Complete, ReadFieldComparison.Different),
            new Fixture("WrongIdentity", """{"id":"another","profile":{},"title":"synthetic"}""",
                false, false, ReadEvidenceCompleteness.Complete, ReadFieldComparison.Unavailable),
            new Fixture("Malformed", "{", false, null, ReadEvidenceCompleteness.Unavailable, ReadFieldComparison.Unavailable),
            new Fixture("DuplicateProperty", """{"id":"fixture","title":"a","title":"b"}""",
                false, null, ReadEvidenceCompleteness.Unavailable, ReadFieldComparison.Unavailable)
        };

        var results = fixtures.Select(fixture =>
        {
            token.ThrowIfCancellationRequested();
            var result = verifier.Verify("fixture", Observe(baseline), Observe(fixture.Body), configuration);
            var details = result.Details!;
            var passed = result.ProtectedDataMatched == fixture.Matched &&
                details.Actual.ResourceIdentityVerified == fixture.Identity &&
                details.Actual.ProtectedFields == fixture.Completeness &&
                details.Fields.Single(field => field.Name == "profile").Comparison == fixture.ProfileComparison;
            return new { fixture.Name, result.BaselineVerified, result.ProtectedDataMatched, Evidence = details, Passed = passed };
        }).ToArray();

        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(new { Scope = "Offline comparison of synthetic JSON.", Results = results }, options));
        return results.All(result => result.Passed) ? 0 : 1;
    }

    private static ObservedResponse Observe(string body) => new("/fixture", new(200, body.Length, null), body);

    private sealed record Fixture(string Name, string Body, bool Matched, bool? Identity, ReadEvidenceCompleteness Completeness,
        ReadFieldComparison ProfileComparison);
}
