using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace BolaDetector.Application;

internal sealed partial record OpenApiDiscoveryStructure(ImmutableArray<OpenApiDiscoveryStructure.Resource> Resources,
    OpenApiDiscoveryStructure.Resource? Target, ImmutableArray<OpenApiDiscoveryStructure.Identifier> Identifiers,
    ImmutableArray<OpenApiDiscoveryEvidence> Evidence, bool NonIdentifierPathParameters, bool SchemaConflict)
{
    private const string SchemaPrefix = "#/components/schemas/";

    internal sealed record Resource(string Key, string Segment, bool IsItem, ImmutableArray<OpenApiDiscoveryEvidence> Evidence);
    internal sealed record Identifier(int Index, string Segment, string? ResourceKey, OpenApiParameterMetadata Parameter,
        ImmutableArray<OpenApiDiscoveryEvidence> Evidence);

    internal static OpenApiDiscoveryStructure Inspect(string path, OpenApiOperationMetadata operation, HashSet<string> itemRoutes)
    {
        var segments = Segments(path);
        var hints = SchemaReferences(operation);
        var declared = FindIdentifiers(segments, operation);
        var resources = ImmutableArray.CreateBuilder<Resource>();
        var interval = new Dictionary<int, string>();
        Resource? target = null;
        var index = PrefixLength(segments);
        while (index < segments.Length && CollectionSegment().IsMatch(segments[index]))
        {
            var key = Key(segments, index + 1);
            var item = declared.ContainsKey(index + 1);
            var last = index == segments.Length - 1 || item && index == segments.Length - 2;
            var matchingSchemas = last ? hints.Where(reference => MatchesName(segments[index], reference[SchemaPrefix.Length..])).ToArray() : [];
            var paired = itemRoutes.Contains(key);
            if (!item && (!last || !paired && matchingSchemas.Length == 0))
                break;

            var evidence = new List<OpenApiDiscoveryEvidence> { new(OpenApiDiscoveryEvidenceKind.PathSegment, key) };
            if (paired && !item)
                evidence.Add(new(OpenApiDiscoveryEvidenceKind.ItemRoute, key));
            evidence.AddRange(matchingSchemas.Select(reference => new OpenApiDiscoveryEvidence(OpenApiDiscoveryEvidenceKind.SchemaReference, reference)));
            var resource = new Resource(key, segments[index], item, DiscoverOpenApi.OrderEvidence(evidence));
            resources.Add(resource);
            if (item)
                interval.Add(index + 1, key);
            if (last)
            {
                target = resource;
                break;
            }
            index += 2;
        }

        var identifiers = declared.OrderBy(item => item.Key).Select(item =>
        {
            var parameter = item.Value;
            var evidence = new List<OpenApiDiscoveryEvidence> { new(OpenApiDiscoveryEvidenceKind.DeclaredPathParameter, parameter.Name) };
            if (HasIdentifierName(parameter.Name))
                evidence.Add(new(OpenApiDiscoveryEvidenceKind.IdentifierName, parameter.Name));
            if (IsUuid(parameter))
                evidence.Add(new(OpenApiDiscoveryEvidenceKind.UuidFormat, "uuid"));
            return new Identifier(item.Key, segments[item.Key], interval.GetValueOrDefault(item.Key), parameter,
                DiscoverOpenApi.OrderEvidence(evidence));
        }).ToImmutableArray();
        var nonIdentifier = operation.Parameters.Any(parameter => parameter.Location == "path" &&
            !identifiers.Any(item => item.Parameter == parameter));
        var conflict = hints.Length > 0 && target is not null &&
            hints.Any(reference => !MatchesName(target.Segment, reference[SchemaPrefix.Length..]));
        return new(resources.ToImmutable(), target, identifiers,
            DiscoverOpenApi.OrderEvidence(resources.SelectMany(item => item.Evidence)
                .Concat(hints.Select(reference => new OpenApiDiscoveryEvidence(OpenApiDiscoveryEvidenceKind.SchemaReference, reference)))),
            nonIdentifier, conflict);
    }

    internal static string? PairedCollection(string path, OpenApiOperationMetadata operation)
    {
        var segments = Segments(path);
        var index = segments.Length - 2;
        return index >= PrefixLength(segments) && CollectionSegment().IsMatch(segments[index]) &&
            FindIdentifiers(segments, operation).ContainsKey(index + 1) ? Key(segments, index + 1) : null;
    }

    private static Dictionary<int, OpenApiParameterMetadata> FindIdentifiers(string[] segments, OpenApiOperationMetadata operation)
    {
        var found = new Dictionary<int, OpenApiParameterMetadata>();
        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            if (segment.Length <= 2 || segment[0] != '{' || segment[^1] != '}')
                continue;
            var name = segment[1..^1];
            var parameter = operation.Parameters.FirstOrDefault(item => item.Location == "path" && item.Name == name);
            if (parameter is { Required: true } && parameter.Schema?.Type is (null or "string" or "integer") &&
                (HasIdentifierName(name) || IsUuid(parameter)))
                found.Add(index, parameter);
        }
        return found;
    }

    private static string[] SchemaReferences(OpenApiOperationMetadata operation) =>
        (operation.RequestBody?.Content ?? []).Concat(operation.Responses.Where(response => response.Status.StartsWith('2'))
                .SelectMany(response => response.Content))
            .SelectMany(media => new[] { media.Schema?.Reference, media.Schema?.ItemsReference })
            .OfType<string>().Where(reference => reference.StartsWith(SchemaPrefix, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static bool MatchesName(string segment, string schemaName) =>
        segment.Equals(schemaName, StringComparison.OrdinalIgnoreCase) ||
        segment.Equals(schemaName + "s", StringComparison.OrdinalIgnoreCase);

    private static bool HasIdentifierName(string name) => name.Equals("id", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("Id", StringComparison.Ordinal) || name.EndsWith("ID", StringComparison.Ordinal) ||
        name.EndsWith("_id", StringComparison.OrdinalIgnoreCase) || name.EndsWith("-id", StringComparison.OrdinalIgnoreCase);

    private static bool IsUuid(OpenApiParameterMetadata parameter) =>
        parameter.Schema is { Type: "string", Format: "uuid" };

    private static string[] Segments(string path) => path.StartsWith('/') ? path[1..].Split('/') : [];
    private static string Key(string[] segments, int count) => "/" + string.Join('/', segments.Take(count));

    private static int PrefixLength(string[] segments)
    {
        var count = segments.Length > 1 && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        if (count + 1 < segments.Length && VersionSegment().IsMatch(segments[count]))
            count++;
        return count;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex CollectionSegment();
    [GeneratedRegex(@"\A[vV][0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionSegment();
}
