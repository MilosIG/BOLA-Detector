using System.Collections.Immutable;

namespace BolaDetector.Application;

public enum OpenApiDiagnosticSeverity { Warning, Error }
public enum OpenApiParameterOrigin { PathItem, Operation }
public enum OpenApiSecurityMode { Inherited, ExplicitEmpty, Explicit }

public sealed record OpenApiInspectionDiagnostic(string Code, OpenApiDiagnosticSeverity Severity, string Location, string Message);
public sealed record OpenApiInspectionResult(OpenApiSpecification? Specification, ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics)
{
    public bool Succeeded => Specification is not null && Diagnostics.All(item => item.Severity != OpenApiDiagnosticSeverity.Error);
}

public sealed record OpenApiSpecification(string OpenApiVersion, string Title, string ApiVersion,
    ImmutableArray<string> Servers, ImmutableArray<OpenApiPathMetadata> Paths, ImmutableArray<OpenApiSchemaComponent> Schemas,
    ImmutableArray<OpenApiSchemeMetadata> SecuritySchemes, ImmutableArray<OpenApiSecurityAlternative> Security);

public sealed record OpenApiPathMetadata(string Template, ImmutableArray<string> Servers, ImmutableArray<OpenApiOperationMetadata> Operations);
public sealed record OpenApiOperationMetadata(string Method, string? OperationId, string? Summary, ImmutableArray<string> Servers,
    ImmutableArray<OpenApiParameterMetadata> Parameters, OpenApiBodyMetadata? RequestBody, ImmutableArray<OpenApiResponseMetadata> Responses,
    OpenApiSecurityMode SecurityMode, ImmutableArray<OpenApiSecurityAlternative> Security);
public sealed record OpenApiParameterMetadata(string Name, string Location, bool Required, OpenApiParameterOrigin Origin,
    OpenApiSchemaMetadata? Schema, string? Reference);
public sealed record OpenApiBodyMetadata(bool Required, string? Reference, ImmutableArray<OpenApiMediaMetadata> Content);
public sealed record OpenApiResponseMetadata(string Status, string? Reference, ImmutableArray<OpenApiMediaMetadata> Content);
public sealed record OpenApiMediaMetadata(string ContentType, OpenApiSchemaMetadata? Schema);
public sealed record OpenApiSchemaMetadata(string? Type, string? Format, string? Reference, string? ItemsReference);
public sealed record OpenApiSchemaComponent(string Name, OpenApiSchemaMetadata Schema, ImmutableArray<OpenApiPropertyMetadata> Properties);
public sealed record OpenApiPropertyMetadata(string Name, bool Required, OpenApiSchemaMetadata Schema);
public sealed record OpenApiSchemeMetadata(string Name, string Type, string? Scheme, string? BearerFormat, string? ParameterName,
    string? ParameterLocation, string? OpenIdConnectUrl, ImmutableArray<OpenApiOAuthFlowMetadata> Flows, string? Reference);
public sealed record OpenApiOAuthFlowMetadata(string Kind, string? AuthorizationUrl, string? TokenUrl, string? RefreshUrl,
    ImmutableArray<string> Scopes);
public sealed record OpenApiSecurityAlternative(ImmutableArray<OpenApiSecurityRequirementMetadata> Schemes);
public sealed record OpenApiSecurityRequirementMetadata(string Scheme, ImmutableArray<string> Scopes);
