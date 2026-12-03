using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using BolaDetector.Application;

namespace BolaDetector.Infrastructure;

public sealed class JsonReadEvidenceVerifier : IReadEvidenceVerifier, ILifecycleReadEvidenceVerifier
{
    public ReadEvidence VerifyDocument(ResourceState baseline, ObservedResponse actual, ValidatedDetectionConfiguration configuration)
    {
        var id = baseline.Identity.Id.ToString("N");
        var expected = new JsonObject { ["id"] = id, ["title"] = LocalHttpRelatedResourceSessions.DocumentTitle(baseline.Value) };
        return Compare(id, (expected, ReadEvidenceIssue.None), Read(actual), true, expected.ToJsonString(), configuration);
    }

    public ReadEvidence Verify(string resourceId, ObservedResponse baseline, ObservedResponse actual,
        ValidatedDetectionConfiguration configuration)
    {
        var expected = Read(baseline);
        var received = ReferenceEquals(baseline, actual) ? expected : Read(actual);
        var baselineSucceeded = baseline.Observation.StatusCode is >= 200 and < 300 && baseline.Observation.Error is null;
        return Compare(resourceId, expected, received, baselineSucceeded, baseline.Body, configuration);
    }

    private static ReadEvidence Compare(string resourceId, (JsonObject? Body, ReadEvidenceIssue Issue) expected,
        (JsonObject? Body, ReadEvidenceIssue Issue) received, bool baselineSucceeded, string? baselineBody,
        ValidatedDetectionConfiguration configuration)
    {
        if (configuration.ProtectedProperties is not { Count: > 0 } ||
            configuration.ProtectedProperties.Any(property => !DetectionInputPolicy.IsProtectedProperty(property)))
            throw new ArgumentException("At least one protected property other than id is required.");

        var baselineIdentity = VerifyIdentity(expected.Body, resourceId);
        var actualIdentity = VerifyIdentity(received.Body, resourceId);
        var canCompare = baselineSucceeded && baselineIdentity == true && actualIdentity == true;
        var fields = configuration.ProtectedProperties.Order(StringComparer.Ordinal).Select(name =>
        {
            var before = GetField(expected.Body, name);
            var after = GetField(received.Body, name);
            var comparison = canCompare && IsComparable(before.Presence) && IsComparable(after.Presence)
                ? JsonNode.DeepEquals(before.Value, after.Value) ? ReadFieldComparison.Equal : ReadFieldComparison.Different
                : ReadFieldComparison.Unavailable;
            return new ReadProtectedFieldEvidence(name, before.Presence, after.Presence, comparison);
        }).ToImmutableArray();

        var baselineFields = Summarize(fields.Count(field => field.Baseline == ReadFieldPresence.Present), fields.Length, expected.Body is not null);
        var actualFields = Summarize(fields.Count(field => field.Actual == ReadFieldPresence.Present), fields.Length, received.Body is not null);
        var comparisonFields = Summarize(fields.Count(field => field.Comparison != ReadFieldComparison.Unavailable), fields.Length, canCompare);
        var verified = baselineSucceeded && baselineIdentity == true && baselineFields == ReadEvidenceCompleteness.Complete;
        var matched = verified && actualIdentity == true && actualFields == ReadEvidenceCompleteness.Complete &&
            fields.All(field => field.Comparison == ReadFieldComparison.Equal);
        return new(verified, matched, matched ? Fingerprint(baselineBody!, fields.Select(field => field.Name)) : null)
        {
            Details = new(new(baselineIdentity, baselineFields, expected.Issue), new(actualIdentity, actualFields, received.Issue),
                fields, comparisonFields)
        };
    }

    private static (JsonObject? Body, ReadEvidenceIssue Issue) Read(ObservedResponse response)
    {
        if (response.Observation.Error is not null || response.Body is null)
            return (null, ReadEvidenceIssue.ObservationUnavailable);
        try
        {
            return EvidenceJson.Parse(response.Body, normalizeScalars: true) is JsonObject body
                ? (body, ReadEvidenceIssue.None)
                : (null, ReadEvidenceIssue.NonObject);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            return (null, ReadEvidenceIssue.InvalidJson);
        }
    }

    private static bool? VerifyIdentity(JsonObject? body, string expected) =>
        body?["id"] is JsonValue id && id.TryGetValue<string>(out var value)
            ? string.Equals(value, expected, StringComparison.Ordinal)
            : null;

    private static (ReadFieldPresence Presence, JsonNode? Value) GetField(JsonObject? body, string name)
    {
        if (body is null)
            return (ReadFieldPresence.Unavailable, null);
        if (!body.TryGetPropertyValue(name, out var value))
            return (ReadFieldPresence.Missing, null);
        if (value is null)
            return (ReadFieldPresence.Null, null);
        return (value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && text.Length == 0
            ? ReadFieldPresence.EmptyString : ReadFieldPresence.Present, value);
    }

    private static bool IsComparable(ReadFieldPresence presence) =>
        presence is ReadFieldPresence.Present or ReadFieldPresence.Null or ReadFieldPresence.EmptyString;

    private static ReadEvidenceCompleteness Summarize(int count, int total, bool assessable) =>
        !assessable ? ReadEvidenceCompleteness.Unavailable :
        count == 0 ? ReadEvidenceCompleteness.Absent :
        count == total ? ReadEvidenceCompleteness.Complete : ReadEvidenceCompleteness.Partial;

    private static string Fingerprint(string baseline, IEnumerable<string> fields)
    {
        // Keep the historical version 1 fingerprint projection for the verified baseline.
        using var json = JsonDocument.Parse(baseline);
        var root = json.RootElement;
        var values = new[] { root.GetProperty("id").GetRawText() }.Concat(fields.Select(name => root.GetProperty(name).GetRawText()));
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));
    }
}
