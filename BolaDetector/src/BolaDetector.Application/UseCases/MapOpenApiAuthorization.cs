using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class MapOpenApiAuthorization(IAuthorizationOracle oracle)
{
    public OpenApiMappingResult Execute(OpenApiDiscoveryResult? discovery, OpenApiMappingConfiguration? mapping,
        ValidatedDetectionConfiguration? model, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new List<OpenApiInspectionDiagnostic>();
        if (discovery is null || !discovery.Succeeded || discovery.Specification is null)
        {
            if (discovery is not null && !discovery.Diagnostics.IsDefault)
                diagnostics.AddRange(discovery.Diagnostics);
            Error(diagnostics, "OM_DISCOVERY", "$", "Successful discovery metadata is required.");
        }
        if (mapping is null || model is null)
            Error(diagnostics, "OM_INPUT", "$", "A mapping and a validated authorization model are required.");
        if (diagnostics.Count != 0)
            return Failure(discovery, mapping, diagnostics);
        if (mapping!.Version != 1)
            Error(diagnostics, "OM_VERSION", "version", "Only mapping version 1 is supported.");
        if (mapping.Resources.IsDefault || mapping.Relationships.IsDefault || mapping.Operations.IsDefault)
            Error(diagnostics, "OM_INPUT", "$", "Version 1 requires resources, relationships, and operations arrays.");
        if (string.IsNullOrWhiteSpace(mapping.AuthorizationModel))
            Error(diagnostics, "OM_INPUT", "authorizationModel", "An explicit authorization model reference is required.");
        if (diagnostics.Count != 0)
            return Failure(discovery, mapping, diagnostics);

        var discoveredOperations = discovery!.Operations.ToDictionary(item => item.Key, StringComparer.Ordinal);
        var resources = ResolveResources(discovery, mapping, model!, diagnostics);
        var relationships = ResolveRelationships(discovery, mapping, resources, diagnostics);
        var operationKeys = new HashSet<string>(StringComparer.Ordinal);
        var operations = new List<ConfirmedOpenApiOperation>();
        var validator = new OpenApiOperationMappingValidation(oracle, model!, resources, relationships, diagnostics);
        for (var index = 0; index < mapping.Operations.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var input = mapping.Operations[index];
            var path = $"operations[{index}]";
            if (input is null || string.IsNullOrWhiteSpace(input.OperationKey) ||
                !discoveredOperations.TryGetValue(input.OperationKey, out var source))
            {
                Error(diagnostics, "OM_OPERATION", path + ".operationKey", "Reference a discovered method-and-path key.");
                continue;
            }
            if (!operationKeys.Add(input.OperationKey))
            {
                Error(diagnostics, "OM_DUPLICATE_OPERATION", path + ".operationKey", "An operation can only be mapped once.");
                continue;
            }

            var operation = validator.Validate(input, source, path);
            operations.Add(operation);
        }

        var unresolved = discoveredOperations.Keys.Where(key => !operationKeys.Contains(key)).Order(StringComparer.Ordinal).ToImmutableArray();
        if (!unresolved.IsEmpty)
            diagnostics.Add(new("OM_UNMAPPED_OPERATION", OpenApiDiagnosticSeverity.Warning, "operations",
                "Every discovered operation requires an explicit mapping or exclusion."));

        if (diagnostics.Any(item => item.Severity == OpenApiDiagnosticSeverity.Error))
            return Failure(discovery, mapping, diagnostics);

        var outcome = unresolved.IsEmpty ? OpenApiMappingOutcome.Valid : OpenApiMappingOutcome.RequiresReview;
        return new(mapping.Version, discovery.Specification, outcome,
            resources.Values.OrderBy(item => item.ResourceKey, StringComparer.Ordinal).ToImmutableArray(),
            relationships.Values.OrderBy(item => item.ParentResourceKey, StringComparer.Ordinal)
                .ThenBy(item => item.ChildResourceKey, StringComparer.Ordinal).ToImmutableArray(),
            outcome == OpenApiMappingOutcome.Valid ? operations.OrderBy(item => item.Mapping.OperationKey, StringComparer.Ordinal).ToImmutableArray() : [],
            unresolved, OrderDiagnostics(diagnostics));
    }

    private static Dictionary<string, OpenApiResourceMapping> ResolveResources(OpenApiDiscoveryResult discovery,
        OpenApiMappingConfiguration mapping, ValidatedDetectionConfiguration model, List<OpenApiInspectionDiagnostic> diagnostics)
    {
        var keys = discovery.Resources.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        var types = model.Resources.Select(item => item.ResourceType).ToHashSet(StringComparer.Ordinal);
        var resolved = new Dictionary<string, OpenApiResourceMapping>(StringComparer.Ordinal);
        for (var index = 0; index < mapping.Resources.Length; index++)
        {
            var item = mapping.Resources[index];
            var path = $"resources[{index}]";
            if (item is null || !keys.Contains(item.ResourceKey))
                Error(diagnostics, "OM_RESOURCE", path + ".resourceKey", "Reference a discovered resource key.");
            else if (!types.Contains(item.ResourceType))
                Error(diagnostics, "OM_RESOURCE_TYPE", path + ".resourceType", "Reference a resource type registered in the authorization model.");
            else if (!resolved.TryAdd(item.ResourceKey, item))
                Error(diagnostics, "OM_DUPLICATE_RESOURCE", path + ".resourceKey", "A resource key can only be mapped once.");
        }
        return resolved;
    }

    private static Dictionary<string, OpenApiRelationshipMapping> ResolveRelationships(OpenApiDiscoveryResult discovery,
        OpenApiMappingConfiguration mapping, Dictionary<string, OpenApiResourceMapping> resources,
        List<OpenApiInspectionDiagnostic> diagnostics)
    {
        var candidates = discovery.Relationships.Select(item => (item.ParentResourceKey, item.ChildResourceKey)).ToHashSet();
        var resolved = new Dictionary<string, OpenApiRelationshipMapping>(StringComparer.Ordinal);
        for (var index = 0; index < mapping.Relationships.Length; index++)
        {
            var item = mapping.Relationships[index];
            var path = $"relationships[{index}]";
            if (item is null || string.IsNullOrWhiteSpace(item.ParentResourceKey) || string.IsNullOrWhiteSpace(item.ChildResourceKey) ||
                !resources.ContainsKey(item.ParentResourceKey) || !resources.ContainsKey(item.ChildResourceKey) ||
                !item.ChildResourceKey.StartsWith(item.ParentResourceKey + "/", StringComparison.Ordinal) ||
                !candidates.Contains((item.ParentResourceKey, item.ChildResourceKey)) ||
                !resolved.TryAdd(item.ChildResourceKey, item))
                Error(diagnostics, "OM_RELATIONSHIP", path, "Confirm one discovered, mapped parent for this child resource.");
        }
        return resolved;
    }

    private static OpenApiMappingResult Failure(OpenApiDiscoveryResult? discovery, OpenApiMappingConfiguration? mapping,
        IEnumerable<OpenApiInspectionDiagnostic> diagnostics) =>
        new(mapping?.Version, discovery?.Specification, OpenApiMappingOutcome.Failed, [], [], [],
            discovery is { Succeeded: true } ? discovery.Operations.Select(item => item.Key).Order(StringComparer.Ordinal).ToImmutableArray() : [],
            OrderDiagnostics(diagnostics));

    internal static void Error(List<OpenApiInspectionDiagnostic> diagnostics, string code, string path, string message) =>
        diagnostics.Add(new(code, OpenApiDiagnosticSeverity.Error, path, message));

    private static ImmutableArray<OpenApiInspectionDiagnostic> OrderDiagnostics(IEnumerable<OpenApiInspectionDiagnostic> diagnostics) =>
        diagnostics.OrderBy(item => item.Location, StringComparer.Ordinal)
            .ThenBy(item => item.Code, StringComparer.Ordinal).ToImmutableArray();
}
