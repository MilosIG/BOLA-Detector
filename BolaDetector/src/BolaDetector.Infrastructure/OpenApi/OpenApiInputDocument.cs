using System.Text.Json;
using System.Text.RegularExpressions;
using BolaDetector.Application;
using SharpYaml;
using SharpYaml.Events;
using SharpYaml.Serialization;

namespace BolaDetector.Infrastructure;

internal static partial class OpenApiInputDocument
{
    internal const int MaximumBytes = 1024 * 1024;
    internal const int MaximumDepth = 64;
    internal const int MaximumNodes = 50000;

    private static readonly HashSet<string> ReferenceSections = new(StringComparer.Ordinal)
    {
        "schemas", "parameters", "requestBodies", "responses", "securitySchemes"
    };

    internal static YamlMappingNode? Load(string text, OpenApiDocumentFormat format,
        List<OpenApiInspectionDiagnostic> diagnostics, CancellationToken token)
    {
        try
        {
            if (format == OpenApiDocumentFormat.Json)
            {
                using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = MaximumDepth });
            }
            using var reader = new StringReader(text);
            var parser = Parser.CreateParser(reader);
            var count = 0;
            var depth = 0;
            var documents = 0;
            while (parser.MoveNext())
            {
                token.ThrowIfCancellationRequested();
                var current = parser.Current!;
                depth += current.NestingIncrease;
                if (++count > MaximumNodes || depth > MaximumDepth)
                    return Fail(diagnostics, "OA_LIMIT", "/", "Document nesting or node count exceeds the inspection limit.");
                if (current is AnchorAlias || current is NodeEvent node && !string.IsNullOrEmpty(node.Anchor))
                    return Fail(diagnostics, "OA_UNSUPPORTED", "/", "YAML anchors and aliases are outside the supported input profile.");
                if (current is DocumentStart && ++documents > 1)
                    return Fail(diagnostics, "OA_UNSUPPORTED", "/", "Only one specification document is supported per input.");
            }
            using var documentReader = new StringReader(text);
            var stream = new YamlStream();
            stream.Load(documentReader);
            if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode root)
                return Fail(diagnostics, "OA_STRUCTURE", "/", "An OpenAPI document must contain an object at its root.");
            return root;
        }
        catch (Exception error) when (error is JsonException or YamlException)
        {
            return Fail(diagnostics, "OA_SYNTAX", "/", "The document is malformed or contains duplicate keys.");
        }
    }

    internal static void Validate(YamlMappingNode root, List<OpenApiInspectionDiagnostic> diagnostics, CancellationToken token)
    {
        var version = Scalar(root, "openapi");
        if (version is null && Get(root, "swagger") is null)
            Add(diagnostics, "OA_STRUCTURE", "/openapi", "An OpenAPI version is required.");
        else if (version is null || !SupportedVersion().IsMatch(version))
            Add(diagnostics, "OA_VERSION", "/openapi", "Only OpenAPI 3.0.x is supported.");

        var info = Get(root, "info");
        if (string.IsNullOrWhiteSpace(Scalar(info, "title")) || string.IsNullOrWhiteSpace(Scalar(info, "version")))
            Add(diagnostics, "OA_STRUCTURE", "/info", "The specification requires an API title and version.");
        if (Get(root, "paths") is not YamlMappingNode)
            Add(diagnostics, "OA_STRUCTURE", "/paths", "The specification requires a paths object.");
        if (Get(root, "security") is { } security && security is not YamlSequenceNode)
            Add(diagnostics, "OA_SECURITY", "/security", "Global security must be an array.");

        CheckReferences(root, root, diagnostics, token);
    }

    private static void CheckReferences(YamlNode node, YamlMappingNode root,
        List<OpenApiInspectionDiagnostic> diagnostics, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (node is YamlSequenceNode sequence)
        {
            foreach (var item in sequence.Children)
                CheckReferences(item, root, diagnostics, token);
        }
        else if (node is YamlMappingNode mapping)
        {
            foreach (var (key, value) in mapping.Children)
            {
                if (key is not YamlScalarNode { Value: { } name })
                {
                    Add(diagnostics, "OA_STRUCTURE", "/", "Object keys must be scalar values.");
                    continue;
                }
                if (name == "$ref")
                    CheckReference(value, root, diagnostics);
                else
                    CheckReferences(value, root, diagnostics, token);
            }
        }
    }

    private static void CheckReference(YamlNode node, YamlMappingNode root, List<OpenApiInspectionDiagnostic> diagnostics)
    {
        if (node is not YamlScalarNode { Value: { Length: > 0 } value })
        {
            Add(diagnostics, "OA_REFERENCE", "/", "A reference must contain a nonempty component pointer.");
            return;
        }
        if (!value.StartsWith('#'))
        {
            Add(diagnostics, "OA_EXTERNAL_REFERENCE", "/", "External references are disabled.");
            return;
        }
        var parts = value.Split('/');
        if (parts is not ["#", "components", var kind, var id] || !ReferenceSections.Contains(kind) ||
            !ComponentName().IsMatch(id))
        {
            Add(diagnostics, "OA_UNSUPPORTED_REFERENCE", "/components", "Only direct pointers to supported component sections are inspected.");
            return;
        }
        if (Get(Get(Get(root, "components"), kind), id) is not YamlMappingNode)
            Add(diagnostics, "OA_UNRESOLVED_REFERENCE", "/components/" + kind, "A component reference has no matching definition.");
    }

    internal static YamlNode? Get(YamlNode? node, string key) =>
        node is YamlMappingNode mapping && mapping.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;
    internal static string? Scalar(YamlNode? node, string key) => (Get(node, key) as YamlScalarNode)?.Value;

    private static YamlMappingNode? Fail(List<OpenApiInspectionDiagnostic> diagnostics, string code, string path, string message)
    {
        Add(diagnostics, code, path, message);
        return null;
    }

    internal static void Add(List<OpenApiInspectionDiagnostic> diagnostics, string code, string path, string message,
        OpenApiDiagnosticSeverity severity = OpenApiDiagnosticSeverity.Error)
    {
        var diagnostic = new OpenApiInspectionDiagnostic(code, severity, path, message);
        if (!diagnostics.Contains(diagnostic))
            diagnostics.Add(diagnostic);
    }

    [GeneratedRegex(@"\A3\.0\.(0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex SupportedVersion();

    [GeneratedRegex(@"\A[A-Za-z0-9._-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex ComponentName();
}
