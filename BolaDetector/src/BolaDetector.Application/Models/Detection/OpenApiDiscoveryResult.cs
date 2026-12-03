using System.Collections.Immutable;

namespace BolaDetector.Application;

public enum OpenApiDiscoveryOutcome { Failed, Candidates, RequiresReview }
public enum OpenApiOperationCandidate { List, Read, Create, Update, Delete, Metadata, Ambiguous, Unsupported }
public enum OpenApiIdentifierRole { Target, Parent, Unassigned }
public enum OpenApiDiscoveryEvidenceKind { PathSegment, DeclaredPathParameter, IdentifierName, UuidFormat, SchemaReference, ItemRoute }

public sealed record OpenApiDiscoveryEvidence(OpenApiDiscoveryEvidenceKind Kind, string Value);
public sealed record OpenApiDiscoveryContext(string OpenApiVersion, string Title, string ApiVersion,
    ImmutableArray<string> Servers, ImmutableArray<OpenApiSchemeMetadata> SecuritySchemes,
    ImmutableArray<OpenApiSecurityAlternative> Security);
public sealed record OpenApiIdentifierCandidate(string OperationKey, int SegmentIndex, string Segment,
    string? ResourceKey, OpenApiIdentifierRole Role, OpenApiParameterMetadata Parameter,
    ImmutableArray<OpenApiDiscoveryEvidence> Evidence);
public sealed record OpenApiDiscoveredOperation(string Key, string Path, OpenApiOperationMetadata Metadata,
    OpenApiOperationCandidate Classification, string? TargetResourceKey, ImmutableArray<string> ResourceKeys,
    ImmutableArray<OpenApiIdentifierCandidate> IdentifierCandidates, ImmutableArray<OpenApiDiscoveryEvidence> Evidence)
{
    internal ImmutableArray<string> PathServers { get; init; } = [];
}
public sealed record OpenApiResourceCandidate(string Key, string CollectionSegment, ImmutableArray<string> Operations,
    ImmutableArray<OpenApiDiscoveryEvidence> Evidence);
public sealed record OpenApiRelationshipCandidate(string ParentResourceKey, string ChildResourceKey,
    ImmutableArray<string> Operations, ImmutableArray<OpenApiDiscoveryEvidence> Evidence);

public sealed record OpenApiDiscoveryResult(OpenApiDiscoveryContext? Specification, OpenApiDiscoveryOutcome Outcome,
    ImmutableArray<OpenApiDiscoveredOperation> Operations, ImmutableArray<OpenApiResourceCandidate> Resources,
    ImmutableArray<OpenApiRelationshipCandidate> Relationships, ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics)
{
    public bool Succeeded => Outcome != OpenApiDiscoveryOutcome.Failed;
}
