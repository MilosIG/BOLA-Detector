using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum OpenApiOperationMeaning { Unspecified, Read, Create, Update, Delete, List, Metadata, Custom }
public enum OpenApiMappingOutcome { Failed, RequiresReview, Valid }

public sealed record OpenApiMappingConfiguration(int Version, string AuthorizationModel,
    ImmutableArray<OpenApiResourceMapping> Resources, ImmutableArray<OpenApiRelationshipMapping> Relationships,
    ImmutableArray<OpenApiOperationMapping> Operations);
public sealed record OpenApiResourceMapping(string ResourceKey, string ResourceType);
public sealed record OpenApiRelationshipMapping(string ParentResourceKey, string ChildResourceKey);
public sealed record OpenApiIdentifierBinding(string ParameterName, string Location, string ResourceKey, OpenApiIdentifierRole Role);
public sealed record OpenApiRuleReference(string ResourceType, string Action);
public sealed record OpenApiOperationMapping(string OperationKey, OpenApiOperationMeaning Meaning, string? TargetResourceKey,
    string? AuthorizationResourceKey, OpenApiRuleReference? Rule, ImmutableArray<OpenApiIdentifierBinding> Identifiers,
    string? ExclusionReason = null);

public sealed record ConfirmedOpenApiOperation(OpenApiDiscoveredOperation Discovery, OpenApiOperationMapping Mapping, AccessRule? Rule)
{
    public bool Excluded => Mapping.ExclusionReason is not null;
    public bool EligibleForScenarioGeneration => !Excluded;
}

public sealed record OpenApiMappingResult(int? MappingVersion, OpenApiDiscoveryContext? Specification, OpenApiMappingOutcome Outcome,
    ImmutableArray<OpenApiResourceMapping> Resources, ImmutableArray<OpenApiRelationshipMapping> Relationships,
    ImmutableArray<ConfirmedOpenApiOperation> Operations, ImmutableArray<string> UnresolvedOperations,
    ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics)
{
    public bool Succeeded => Outcome == OpenApiMappingOutcome.Valid;
    public bool EligibleForScenarioGeneration => Succeeded && Operations.Any(operation => operation.EligibleForScenarioGeneration);
}
