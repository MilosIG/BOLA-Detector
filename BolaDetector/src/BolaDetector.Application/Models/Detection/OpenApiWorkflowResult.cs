using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum OpenApiWorkflowOutcome { Failed, Incomplete, Validated }
public enum OpenApiWorkflowStage { Inspection, Discovery, Mapping, Coverage, Planning, Consistency }
public enum OpenApiStageStatus { NotExecuted, Completed, Failed }
public enum OpenApiParameterSupport { ConfirmedIdentifier, OptionalOutsideModel, RequiredOutsideModel }

public sealed record OpenApiWorkflowStageResult(OpenApiWorkflowStage Stage, OpenApiStageStatus Status, string? Outcome);
public sealed record OpenApiWorkflowDiscovery(OpenApiDiscoveryOutcome Outcome, ImmutableArray<string> OperationKeys,
    ImmutableArray<OpenApiResourceCandidate> Resources, ImmutableArray<OpenApiRelationshipCandidate> Relationships)
{
    public int OperationCount => OperationKeys.Length;
    public int ResourceCount => Resources.Length;
    public int RelationshipCount => Relationships.Length;
}

public sealed record OpenApiWorkflowOperationMapping(string OperationKey, OpenApiOperationMeaning Action,
    string? TargetResourceKey, string? TargetResourceType, string? AuthorizationResourceKey, AccessRule? Rule, string? ExclusionReason);

public sealed record OpenApiWorkflowMapping(int? Version, OpenApiMappingOutcome Outcome, ImmutableArray<OpenApiResourceMapping> Resources,
    ImmutableArray<OpenApiRelationshipMapping> Relationships, ImmutableArray<OpenApiWorkflowOperationMapping> Operations,
    ImmutableArray<string> UnresolvedOperations);

public sealed record OpenApiParameterContract(string Name, string Location, bool Required, OpenApiParameterOrigin Origin,
    OpenApiSchemaMetadata? Schema, string? ParameterReference, OpenApiIdentifierBinding? Identifier, OpenApiParameterSupport Support);

public sealed record OpenApiOperationParameterContract(string OperationKey, bool RequiresBody, bool Consistent,
    ImmutableArray<OpenApiParameterContract> Parameters);

public sealed record OpenApiWorkflowConsistency(ImmutableArray<OpenApiOperationParameterContract> ParameterContracts,
    ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics)
{
    public bool Succeeded => Diagnostics.All(item => item.Severity != OpenApiDiagnosticSeverity.Error);
}

public sealed record OpenApiWorkflowResult(OpenApiCoverageSpecification? Specification, OpenApiWorkflowOutcome Outcome,
    ImmutableArray<OpenApiWorkflowStageResult> Stages, OpenApiWorkflowDiscovery? Discovery, OpenApiWorkflowMapping? Mapping,
    OpenApiCoverageResult? Coverage, OpenApiVerificationPlan? Plan, OpenApiWorkflowConsistency? Consistency,
    ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics)
{
    public bool Succeeded => Outcome != OpenApiWorkflowOutcome.Failed;
    public ImmutableArray<string> SupportedCapabilities =>
        ["Local OpenAPI 3.0.x inspection and discovery", "Explicit mappings and target-scoped Read policy planning"];
    public ImmutableArray<string> Limitations =>
        ["Parameter contracts are descriptive. Concrete values and complete schema or serialization constraints are outside the model.",
            "Logical plans provide no execution readiness or observed authorization evidence."];
}
