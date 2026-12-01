using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using BolaDetector.Application;
using BolaDetector.Domain;

namespace BolaDetector.Infrastructure;

internal static class RecordedEvidenceArtifactJson
{
    internal const int MaximumDepth = 32;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions Options = CreateOptions();

    internal static void Write(Stream output, RecordedEvidenceArtifact artifact)
    {
        var sequence = artifact.Sequence;
        var canonical = artifact with
        {
            Evidence = artifact.Evidence is ArtifactReadEvidence read
                ? read with { ProtectedDataFingerprint = read.ProtectedDataFingerprint?.ToLowerInvariant() } : artifact.Evidence,
            Sequence = sequence is null ? null : sequence with
            {
                Resources = [.. sequence.Resources.OrderBy(item => item.Id, StringComparer.Ordinal)],
                Relationships = [.. sequence.Relationships.OrderBy(item => item.Source, StringComparer.Ordinal)
                    .ThenBy(item => item.Target, StringComparer.Ordinal).ThenBy(item => item.Kind)],
                Steps = [.. sequence.Steps.Select(item => item with { Dependencies = [.. item.Dependencies.Order(StringComparer.Ordinal)] })]
            }
        };
        JsonSerializer.Serialize(output, canonical, Options);
    }

    internal static RecordedEvidenceArtifactResult Read(ReadOnlyMemory<byte> input, CancellationToken token)
    {
        JsonDocument document;
        try
        {
            StrictUtf8.GetCharCount(input.Span);
            document = JsonDocument.Parse(input, new JsonDocumentOptions { MaxDepth = MaximumDepth });
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        {
            return Failure("RA_JSON", "$", "Expected well-formed UTF-8 JSON within the nesting limit.");
        }

        using (document)
        {
            var root = document.RootElement;
            try
            {
                if (!UniqueProperties(root, token))
                    return Failure("RA_DUPLICATE_PROPERTY", "$", "JSON object property names must be unique.");
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Version", out var version) ||
                    version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var value))
                    return Failure("RA_STRUCTURE", "version", "The artifact must declare an integer version.");
                if (value != ValidateRecordedEvidenceArtifact.CurrentVersion)
                    return Failure("RA_VERSION", "version", "Only artifact version 1 is supported.");
                if (!root.TryGetProperty("Evidence", out var evidence) || evidence.ValueKind != JsonValueKind.Object ||
                    !evidence.TryGetProperty("Category", out var category))
                    return Failure("RA_STRUCTURE", "evidence", "An evidence object with a category is required.");
                if (category.ValueKind != JsonValueKind.String || category.GetString() is not ("Read" or "Write" or "Delete"))
                    return Failure("RA_EVIDENCE_CATEGORY", "evidence.category", "The evidence category is unsupported.");

                return root.Deserialize<RecordedEvidenceArtifact>(Options) is { } artifact
                    ? new(artifact, [])
                    : Failure("RA_STRUCTURE", "$", "A version 1 artifact object is required.");
            }
            catch (Exception error) when (error is JsonException or NotSupportedException)
            {
                return Failure("RA_STRUCTURE", "$", "Artifact fields are missing, unknown or of the wrong type.");
            }
            catch (InvalidOperationException)
            {
                return Failure("RA_JSON", "$", "The JSON contains invalid text data.");
            }
        }
    }

    private static bool UniqueProperties(JsonElement element, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().All(item => UniqueProperties(item, token));
        if (element.ValueKind != JsonValueKind.Object)
            return true;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return element.EnumerateObject().All(item => names.Add(item.Name) && UniqueProperties(item.Value, token));
    }

    private static JsonSerializerOptions CreateOptions()
    {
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
            var fields = VersionOneFields(type.Type);
            if (fields.Length == 0)
                return;
            for (var index = type.Properties.Count - 1; index >= 0; index--)
            {
                var property = type.Properties[index];
                var order = Array.IndexOf(fields, property.Name);
                if (order < 0)
                    type.Properties.RemoveAt(index);
                else
                {
                    property.IsRequired = true;
                    property.Order = order;
                }
            }
        });
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            MaxDepth = MaximumDepth,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
        };
        options.MakeReadOnly();
        return options;
    }

    private static string[] VersionOneFields(Type type)
    {
        if (type == typeof(RecordedEvidenceArtifact))
            return ["Version",
                "Id",
                "AssessmentId",
                "Operation",
                "Source",
                "OriginalVerdict",
                "ExecutionId",
                "ScenarioId",
                "LogicalResource",
                "ResourceType",
                "Rule",
                "ExpectedAllowed",
                "Evidence",
                "Sequence",
                "UnresolvedCleanup",
                "Limitations"];
        if (type == typeof(ArtifactReadEvidence))
            return ["StatusCode", "Issue", "BodyBytes", "ResponseError", "ProtectedDataFingerprint", "BaselineVerified", "ProtectedDataMatched"];
        if (type == typeof(ArtifactWriteEvidence))
            return ["StatusCode",
                "Issue",
                "OperationOrder",
                "BeforeAvailable",
                "AfterAvailable",
                "Comparison",
                "BeforeOrder",
                "AfterOrder",
                "Isolated",
                "LifecycleOutcome"];
        if (type == typeof(ArtifactDeleteEvidence))
            return ["StatusCode",
                "Issue",
                "OperationOrder",
                "BeforeAvailable",
                "AfterAvailable",
                "BaselineVerified",
                "ResultingState",
                "Comparison",
                "BeforeOrder",
                "AfterOrder",
                "Isolated",
                "LifecycleOutcome"];
        if (type == typeof(ArtifactSequence))
            return ["ExecutionId", "Source", "Resources", "Relationships", "Steps"];
        if (type == typeof(ArtifactSequenceStep))
            return ["Id", "Order", "Category", "LogicalResource", "Dependencies", "Outcome", "Availability", "Comparison", "ParentVerified"];
        if (type == typeof(RelatedResource))
            return ["Id", "Type"];
        if (type == typeof(ResourceRelationship))
            return ["Source", "Target", "Kind"];
        if (type == typeof(AccessRule))
            return ["ResourceType", "Action", "RequireOwner", "RequireSameOrganization"];
        return [];
    }

    private static RecordedEvidenceArtifactResult Failure(string code, string location, string message) =>
        new(null, [new(code, location, message)]);
}
