using System.Collections.Immutable;

namespace BolaDetector.Application;

public sealed class DiscoverOpenApi
{
    public OpenApiDiscoveryResult Execute(OpenApiInspectionResult? inspection, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (inspection is null)
            return Failure([new("OD_INPUT", OpenApiDiagnosticSeverity.Error, "/", "Inspection metadata is required.")]);
        var inspectedDiagnostics = inspection.Diagnostics.IsDefault ? [] : inspection.Diagnostics;
        if (inspection.Specification is not { } specification ||
            inspectedDiagnostics.Any(item => item.Severity == OpenApiDiagnosticSeverity.Error))
            return Failure([.. inspectedDiagnostics,
                new("OD_INSPECTION_FAILED", OpenApiDiagnosticSeverity.Error, "/", "Discovery requires successful inspection.")]);

        var diagnostics = inspectedDiagnostics.ToList();
        if (specification.Paths.IsDefault || specification.Paths.Any(path => path.Operations.IsDefault))
            return Failure([.. diagnostics,
                new("OD_INPUT", OpenApiDiagnosticSeverity.Error, "/paths", "The normalized path and operation collections are required.")]);
        var inputs = specification.Paths.SelectMany(path => path.Operations.Select(operation =>
            new OperationInput(path.Template, operation) { PathServers = path.Servers })).OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
        if (inputs.Select(item => item.Key).Distinct(StringComparer.Ordinal).Count() != inputs.Length)
            return Failure([.. diagnostics,
                new("OD_DUPLICATE_OPERATION", OpenApiDiagnosticSeverity.Error, "/paths", "A method and path must identify a single operation.")]);

        if (inputs.Length == 0)
            Warn(diagnostics, "OD_NO_OPERATIONS", "/paths", "The specification declares no operations.");
        var duplicateIds = inputs.Where(item => !string.IsNullOrWhiteSpace(item.Metadata.OperationId))
            .GroupBy(item => item.Metadata.OperationId, StringComparer.Ordinal).Where(group => group.Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var itemRoutes = inputs.Select(item => OpenApiDiscoveryStructure.PairedCollection(item.Path, item.Metadata))
            .OfType<string>().ToHashSet(StringComparer.Ordinal);

        var operations = ImmutableArray.CreateBuilder<OpenApiDiscoveredOperation>(inputs.Length);
        var resources = new List<(string Operation, OpenApiDiscoveryStructure.Resource Resource)>();
        var relationships = new List<(string Operation, string Parent, OpenApiDiscoveryStructure.Resource Child)>();
        foreach (var input in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var structure = OpenApiDiscoveryStructure.Inspect(input.Path, input.Metadata, itemRoutes);
            var classification = Classify(input.Metadata.Method, structure.Target);
            if (string.IsNullOrWhiteSpace(input.Metadata.OperationId))
                Warn(diagnostics, "OD_MISSING_OPERATION_ID", input.Key, "The method and path identify this operation in the absence of an operationId.");
            else if (duplicateIds.Contains(input.Metadata.OperationId))
                Warn(diagnostics, "OD_DUPLICATE_OPERATION_ID", input.Key, "The operationId is shared by multiple operations.");
            if (structure.Target is null)
                Warn(diagnostics, "OD_AMBIGUOUS_PATH", input.Key, "The target resource requires an explicit mapping.");
            if (classification is OpenApiOperationCandidate.Ambiguous or OpenApiOperationCandidate.Unsupported)
                Warn(diagnostics, "OD_CLASSIFICATION", input.Key, "The operation has no unambiguous conventional classification candidate.");
            if (structure.NonIdentifierPathParameters)
                Warn(diagnostics, "OD_NON_RESOURCE_PARAMETER", input.Key, "Some path parameters lack identifier evidence.");
            if (structure.SchemaConflict)
                Warn(diagnostics, "OD_SCHEMA_HINTS", input.Key, "Named payload schemas do not establish one matching resource mapping.");

            var candidates = structure.Identifiers.Select(item => new OpenApiIdentifierCandidate(input.Key, item.Index,
                item.Segment, item.ResourceKey, item.ResourceKey is null || structure.Target is null ? OpenApiIdentifierRole.Unassigned
                    : item.ResourceKey == structure.Target?.Key ? OpenApiIdentifierRole.Target : OpenApiIdentifierRole.Parent,
                item.Parameter, item.Evidence)).ToImmutableArray();
            if (candidates.Length > 1)
                Warn(diagnostics, "OD_MULTIPLE_IDENTIFIERS", input.Key, "Multiple identifiers require explicit resource-role selection.");

            operations.Add(new(input.Key, input.Path, input.Metadata, classification, structure.Target?.Key,
                structure.Resources.Select(resource => resource.Key).ToImmutableArray(), candidates, structure.Evidence)
            { PathServers = input.PathServers });
            for (var index = 0; index < structure.Resources.Length; index++)
            {
                var resource = structure.Resources[index];
                resources.Add((input.Key, resource));
                if (index > 0)
                    relationships.Add((input.Key, structure.Resources[index - 1].Key, resource));
            }
        }

        var resourceCandidates = resources.GroupBy(item => item.Resource.Key, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new OpenApiResourceCandidate(group.Key, group.First().Resource.Segment,
                group.Select(item => item.Operation).Distinct(StringComparer.Ordinal).ToImmutableArray(),
                OrderEvidence(group.SelectMany(item => item.Resource.Evidence)))).ToImmutableArray();
        var relationshipCandidates = relationships.GroupBy(item => (item.Parent, item.Child.Key))
            .OrderBy(group => group.Key.Parent, StringComparer.Ordinal).ThenBy(group => group.Key.Key, StringComparer.Ordinal)
            .Select(group => new OpenApiRelationshipCandidate(group.Key.Parent, group.Key.Key,
                group.Select(item => item.Operation).Distinct(StringComparer.Ordinal).ToImmutableArray(),
                [new(OpenApiDiscoveryEvidenceKind.PathSegment, group.Key.Key)])).ToImmutableArray();
        var outcome = diagnostics.Count == 0 ? OpenApiDiscoveryOutcome.Candidates : OpenApiDiscoveryOutcome.RequiresReview;
        return new(new(specification.OpenApiVersion, specification.Title, specification.ApiVersion, specification.Servers,
                specification.SecuritySchemes, specification.Security),
            outcome, operations.MoveToImmutable(), resourceCandidates, relationshipCandidates, OrderDiagnostics(diagnostics));
    }

    private static OpenApiOperationCandidate Classify(string method, OpenApiDiscoveryStructure.Resource? target) =>
        (method, target?.IsItem) switch
        {
            ("OPTIONS" or "TRACE", _) => OpenApiOperationCandidate.Unsupported,
            ("GET", true) => OpenApiOperationCandidate.Read,
            ("GET", false) => OpenApiOperationCandidate.List,
            ("POST", false) => OpenApiOperationCandidate.Create,
            ("PUT" or "PATCH", true) => OpenApiOperationCandidate.Update,
            ("DELETE", true) => OpenApiOperationCandidate.Delete,
            ("HEAD", not null) => OpenApiOperationCandidate.Metadata,
            ("GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD", _) => OpenApiOperationCandidate.Ambiguous,
            _ => OpenApiOperationCandidate.Unsupported
        };

    internal static ImmutableArray<OpenApiDiscoveryEvidence> OrderEvidence(IEnumerable<OpenApiDiscoveryEvidence> items) =>
        items.Distinct().OrderBy(item => item.Kind).ThenBy(item => item.Value, StringComparer.Ordinal).ToImmutableArray();

    private static ImmutableArray<OpenApiInspectionDiagnostic> OrderDiagnostics(IEnumerable<OpenApiInspectionDiagnostic> items) =>
        items.OrderBy(item => item.Severity).ThenBy(item => item.Location, StringComparer.Ordinal)
            .ThenBy(item => item.Code, StringComparer.Ordinal).ToImmutableArray();

    private static OpenApiDiscoveryResult Failure(IEnumerable<OpenApiInspectionDiagnostic> diagnostics) =>
        new(null, OpenApiDiscoveryOutcome.Failed, [], [], [], OrderDiagnostics(diagnostics));

    private static void Warn(List<OpenApiInspectionDiagnostic> diagnostics, string code, string location, string message) =>
        diagnostics.Add(new(code, OpenApiDiagnosticSeverity.Warning, location, message));

    private sealed record OperationInput(string Path, OpenApiOperationMetadata Metadata)
    {
        public ImmutableArray<string> PathServers { get; init; } = [];
        public string Key => Metadata.Method + " " + Path;
    }
}
