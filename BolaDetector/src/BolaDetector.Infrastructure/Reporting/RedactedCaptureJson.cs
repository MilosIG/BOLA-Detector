using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;

namespace BolaDetector.Infrastructure;

public sealed record CaptureExportMetadata(CaptureProducer Producer, ImmutableArray<string> Secrets = default);

public sealed class RedactedCaptureJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false, namingPolicy: null) }
    };

    public Task<CaptureExportMetadata> LoadExportMetadataAsync(string path, CancellationToken cancellationToken) =>
        LoadAsync<CaptureExportMetadata>(path, cancellationToken);

    public async Task<RedactedCaptureArtifact> WriteAsync(string path, RedactedCapturePayload payload,
        ImmutableArray<string> secrets, CancellationToken cancellationToken)
    {
        Validate(payload);
        var encoded = JsonSerializer.SerializeToUtf8Bytes(payload, Options);
        if (!secrets.IsDefaultOrEmpty)
        {
            using var document = JsonDocument.Parse(encoded);
            if (ContainsSecret(document.RootElement, secrets))
                throw new InvalidDataException("A configured secret occurs in retained capture metadata.");
        }

        var artifact = new RedactedCaptureArtifact(payload, Convert.ToHexString(SHA256.HashData(encoded)));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(artifact, Options);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await output.WriteAsync(bytes, cancellationToken);
        return artifact;
    }

    public async Task<RedactedCaptureArtifact> LoadVerifiedAsync(string path, CancellationToken cancellationToken)
    {
        var artifact = await LoadAsync<RedactedCaptureArtifact>(path, cancellationToken);
        if (artifact.Payload is null || artifact.Sha256 is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit))
            throw new InvalidDataException("The artifact digest or payload is missing.");
        var expected = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(artifact.Payload, Options));
        if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest), expected))
            throw new InvalidDataException("The redacted capture integrity digest does not match.");
        Validate(artifact.Payload);
        return artifact;
    }

    private static async Task<T> LoadAsync<T>(string path, CancellationToken cancellationToken) where T : class
    {
        await using var input = File.OpenRead(path);
        if (input.Length > 512 * 1024)
            throw new InvalidDataException("Capture data exceeds the supported size.");
        using var document = await JsonDocument.ParseAsync(input, cancellationToken: cancellationToken);
        if (HasDuplicateProperties(document.RootElement))
            throw new InvalidDataException("Capture JSON contains duplicate properties.");
        return document.RootElement.Deserialize<T>(Options)
            ?? throw new InvalidDataException("Capture data is missing.");
    }

    private static void Validate(RedactedCapturePayload payload)
    {
        if (payload.FormatVersion != 1 || payload.RedactionPolicyVersion != 1)
            throw new InvalidDataException("The redacted capture or redaction policy version is unsupported.");
        if (payload.Producer is not { } producer || !Label(producer.SourceId) || !Label(producer.Producer) ||
            !Label(producer.ProducerVersion) || !Label(payload.CaseId) || !Label(payload.LogicalResource) ||
            payload.CreatedAt == default || payload.OriginalExecutionId == Guid.Empty ||
            payload.Source is not (AuthorizationEvidenceSource.ControlledIntegrationTest or AuthorizationEvidenceSource.Synthetic) ||
            payload.Comparison is null)
            throw new InvalidDataException("Required capture provenance is missing or invalid.");

        if (payload.Observations.IsDefault || payload.Observations.Length != 2 || payload.Observations.Any(item => item is null ||
            item.ExecutionId != payload.OriginalExecutionId || item.Method != "GET" || !Label(item.Actor) || !Label(item.Owner) ||
            item.ActorOrganizationId == Guid.Empty || item.OrganizationId == Guid.Empty ||
            !Guid.TryParseExact(item.ResourceId, "N", out var resourceId) || resourceId == Guid.Empty ||
            item.Route != "/documents/" + item.ResourceId || !OperationKey(item.OperationKey) ||
            item.BodyBytes is < 0 or > 65536 || item.StatusCode is < 100 or > 599 || item.Order <= 0))
            throw new InvalidDataException("Capture observation scope or HTTP metadata is invalid.");

        var baseline = payload.Observations[0];
        var actual = payload.Observations[1];
        if (baseline == actual || (baseline.Order.HasValue && baseline.Order == actual.Order) ||
            (baseline.Order < actual.Order && baseline.Timestamp > actual.Timestamp) ||
            (baseline.Order > actual.Order && baseline.Timestamp < actual.Timestamp) ||
            baseline.ResourceId != actual.ResourceId || baseline.OperationKey != actual.OperationKey ||
            baseline.Owner != actual.Owner || baseline.OrganizationId != actual.OrganizationId || baseline.Actor != baseline.Owner)
            throw new InvalidDataException("The observation pair is duplicated or inconsistently scoped or ordered.");

        var comparison = payload.Comparison;
        if ((comparison.ProtectedDataMatched && (!comparison.BaselineVerified || !comparison.SemanticComparisonComplete)) ||
            (comparison.BaselineVerified && (baseline.ResponseError || baseline.StatusCode is not (>= 200 and < 300))) ||
            (comparison.EmptyResponseObserved && (actual.BodyBytes != 0 || comparison.SemanticComparisonComplete)))
            throw new InvalidDataException("Prepared evidence is inconsistent with captured HTTP metadata.");
    }

    private static bool Label(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private static bool OperationKey(string? value) => value is { Length: > 17 and <= 160 } &&
        value.StartsWith("GET /documents/{", StringComparison.Ordinal) && value.EndsWith('}') && Label(value[16..^1]);

    private static bool ContainsSecret(JsonElement value, ImmutableArray<string> secrets) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().Any(item => ContainsSecret(item.Value, secrets)),
        JsonValueKind.Array => value.EnumerateArray().Any(item => ContainsSecret(item, secrets)),
        JsonValueKind.String => secrets.Any(secret => !string.IsNullOrEmpty(secret) &&
            value.GetString()!.Contains(secret, StringComparison.Ordinal)),
        _ => false
    };

    private static bool HasDuplicateProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().Any(HasDuplicateProperties);
        if (value.ValueKind != JsonValueKind.Object)
            return false;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return value.EnumerateObject().Any(property => !names.Add(property.Name) || HasDuplicateProperties(property.Value));
    }
}
