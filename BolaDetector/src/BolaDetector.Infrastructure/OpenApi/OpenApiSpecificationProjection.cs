using System.Collections.Immutable;
using System.Text.RegularExpressions;
using BolaDetector.Application;
using Microsoft.OpenApi.Interfaces;
using Microsoft.OpenApi.Models;
using SharpYaml.Serialization;

namespace BolaDetector.Infrastructure;

internal sealed partial class OpenApiSpecificationProjection(OpenApiDocument document, YamlMappingNode syntax,
    List<OpenApiInspectionDiagnostic> diagnostics, CancellationToken cancellationToken)
{
    private readonly HashSet<string> operationIds = new(StringComparer.Ordinal);

    public OpenApiSpecification Project()
    {
        var security = Security(document.SecurityRequirements);
        var paths = document.Paths.OrderBy(item => item.Key, StringComparer.Ordinal)
            .Select(item => Path(item.Key, item.Value, security)).ToImmutableArray();
        var schemas = Ordered(document.Components?.Schemas).Select(item => SchemaComponent(item.Key, item.Value)).ToImmutableArray();
        var schemes = Ordered(document.Components?.SecuritySchemes).Select(item => Scheme(item.Key, item.Value)).ToImmutableArray();
        return new(OpenApiInputDocument.Scalar(syntax, "openapi")!, document.Info.Title, document.Info.Version,
            Servers(document.Servers), paths, schemas, schemes, security);
    }

    private OpenApiPathMetadata Path(string template, OpenApiPathItem path, ImmutableArray<OpenApiSecurityAlternative> inherited)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var raw = OpenApiInputDocument.Get(OpenApiInputDocument.Get(syntax, "paths"), template);
        if (OpenApiInputDocument.Get(raw, "$ref") is not null)
            Error("OA_UNSUPPORTED_REFERENCE", "/paths", "Path item references are outside the supported input profile.");
        var placeholders = TemplateParameter().Matches(template).Select(match => match.Groups[1].Value).ToArray();
        var remaining = TemplateParameter().Replace(template, "");
        if (!template.StartsWith('/') || remaining.Contains('{') || remaining.Contains('}') ||
            placeholders.Distinct(StringComparer.Ordinal).Count() != placeholders.Length)
            Error("OA_PATH_TEMPLATE", "/paths", "A path has an invalid template.");

        var pathParameters = Parameters(path.Parameters, OpenApiParameterOrigin.PathItem);
        CheckPathParameters(pathParameters.Values, placeholders, requireAll: false);
        var operations = path.Operations.OrderBy(item => item.Key.ToString(), StringComparer.Ordinal)
            .Select(item => Operation(item.Key.ToString(), item.Value, raw, pathParameters, placeholders, inherited)).ToImmutableArray();
        return new(template, Servers(path.Servers), operations);
    }

    private OpenApiOperationMetadata Operation(string method, OpenApiOperation operation, YamlNode? pathSyntax,
        Dictionary<(string Location, string Name), OpenApiParameterMetadata> inheritedParameters, string[] placeholders,
        ImmutableArray<OpenApiSecurityAlternative> inheritedSecurity)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.IsNullOrEmpty(operation.OperationId) && !operationIds.Add(operation.OperationId))
            Error("OA_OPERATION_ID", "/paths", "Operation identifiers must be unique.");

        var effective = new Dictionary<(string Location, string Name), OpenApiParameterMetadata>(inheritedParameters);
        foreach (var (key, value) in Parameters(operation.Parameters, OpenApiParameterOrigin.Operation))
            effective[key] = value;
        CheckPathParameters(effective.Values, placeholders, requireAll: true);

        var raw = OpenApiInputDocument.Get(pathSyntax, method.ToLowerInvariant());
        var explicitSecurity = OpenApiInputDocument.Get(raw, "security");
        if (explicitSecurity is not null and not YamlSequenceNode)
            Error("OA_SECURITY", "/paths", "Operation security must be an array.");
        var security = explicitSecurity is null ? inheritedSecurity : Security(operation.Security);
        var mode = explicitSecurity is null ? OpenApiSecurityMode.Inherited
            : security.IsEmpty ? OpenApiSecurityMode.ExplicitEmpty : OpenApiSecurityMode.Explicit;

        var responses = Ordered(operation.Responses).Select(item => Response(item.Key, item.Value)).ToImmutableArray();
        if (responses.IsEmpty)
            Error("OA_RESPONSES", "/paths", "Each operation must declare at least one response.");
        if (operation.Callbacks?.Count > 0)
            Warn("OA_UNSUPPORTED", "/paths", "Callback metadata is outside the inspected operation profile.");

        return new(method.ToUpperInvariant(), operation.OperationId, operation.Summary, Servers(operation.Servers),
            effective.Values.OrderBy(item => item.Location, StringComparer.Ordinal).ThenBy(item => item.Name, StringComparer.Ordinal)
                .ToImmutableArray(), Body(operation.RequestBody), responses, mode, security);
    }

    private Dictionary<(string Location, string Name), OpenApiParameterMetadata> Parameters(
        IEnumerable<OpenApiParameter>? parameters, OpenApiParameterOrigin origin)
    {
        var items = new Dictionary<(string Location, string Name), OpenApiParameterMetadata>();
        foreach (var item in parameters ?? [])
        {
            var resolved = Resolve(item, document.Components?.Parameters, ReferenceType.Parameter);
            if (resolved is null)
                continue;
            if (string.IsNullOrWhiteSpace(resolved.Name) || resolved.In is null)
            {
                Error("OA_PARAMETER", "/paths", "The parameter name and location are required.");
                continue;
            }
            var location = resolved.In.Value.ToString().ToLowerInvariant();
            if (resolved.Content?.Count > 0)
                Warn("OA_UNSUPPORTED", "/paths", "Parameter content metadata is outside the inspected profile.");
            if (!items.TryAdd((location, resolved.Name), new(resolved.Name, location, resolved.Required, origin,
                Schema(resolved.Schema), Reference(item))))
                Error("OA_PARAMETER", "/paths", "A parameter name and location may only occur once per declaration level.");
        }
        return items;
    }

    private void CheckPathParameters(IEnumerable<OpenApiParameterMetadata> parameters, string[] placeholders, bool requireAll)
    {
        var pathParameters = parameters.Where(item => item.Location == "path").ToArray();
        var names = pathParameters.Select(item => item.Name);
        if (pathParameters.Any(item => !item.Required || !placeholders.Contains(item.Name, StringComparer.Ordinal)) ||
            requireAll && placeholders.Except(names, StringComparer.Ordinal).Any())
            Error("OA_PATH_PARAMETER", "/paths", "Path parameters must be required and match the template placeholders.");
    }

    private OpenApiBodyMetadata? Body(OpenApiRequestBody? item)
    {
        var resolved = Resolve(item, document.Components?.RequestBodies, ReferenceType.RequestBody);
        return resolved is null ? null : new(resolved.Required, Reference(item), Media(resolved.Content));
    }

    private OpenApiResponseMetadata Response(string status, OpenApiResponse item)
    {
        if (!ResponseStatus().IsMatch(status))
            Error("OA_RESPONSES", "/paths", "A response key must be an HTTP status, a status range, or default.");
        var resolved = Resolve(item, document.Components?.Responses, ReferenceType.Response);
        return new(status, Reference(item), Media(resolved?.Content));
    }

    private ImmutableArray<OpenApiMediaMetadata> Media(IDictionary<string, OpenApiMediaType>? content) =>
        Ordered(content).Select(item => new OpenApiMediaMetadata(item.Key, Schema(item.Value.Schema))).ToImmutableArray();

    private OpenApiSchemaComponent SchemaComponent(string name, OpenApiSchema schema) =>
        new(name, Schema(schema)!, Ordered(schema.Properties).Select(item =>
            new OpenApiPropertyMetadata(item.Key, schema.Required?.Contains(item.Key) == true, Schema(item.Value)!)).ToImmutableArray());

    private OpenApiSchemaMetadata? Schema(OpenApiSchema? schema)
    {
        if (schema is null)
            return null;
        var resolved = Resolve(schema, document.Components?.Schemas, ReferenceType.Schema);
        if (resolved?.OneOf?.Count > 0 || resolved?.AllOf?.Count > 0 || resolved?.AnyOf?.Count > 0 ||
            resolved?.Not is not null || resolved?.Discriminator is not null)
            Warn("OA_SCHEMA_PROFILE", "/components/schemas", "Schema composition is not expanded by inspection.");
        return new(resolved?.Type, resolved?.Format, Reference(schema), Reference(resolved?.Items));
    }

    private ImmutableArray<OpenApiSecurityAlternative> Security(IEnumerable<OpenApiSecurityRequirement>? alternatives) =>
        (alternatives ?? []).Select(requirement => new OpenApiSecurityAlternative(requirement.Select(pair =>
        {
            var name = pair.Key.Reference?.Id;
            if (string.IsNullOrEmpty(name) || document.Components?.SecuritySchemes?.ContainsKey(name) != true)
                Error("OA_SECURITY", "/security", "A security requirement names an undeclared scheme.");
            return new OpenApiSecurityRequirementMetadata(name ?? "", pair.Value.Order(StringComparer.Ordinal).ToImmutableArray());
        }).OrderBy(item => item.Scheme, StringComparer.Ordinal).ToImmutableArray())).ToImmutableArray();

    private OpenApiSchemeMetadata Scheme(string name, OpenApiSecurityScheme item)
    {
        var scheme = Resolve(item, document.Components?.SecuritySchemes, ReferenceType.SecurityScheme);
        var flows = scheme?.Flows;
        var metadata = new[]
        {
            Flow("authorizationCode", flows?.AuthorizationCode), Flow("clientCredentials", flows?.ClientCredentials),
            Flow("implicit", flows?.Implicit), Flow("password", flows?.Password)
        };
        return new(name, scheme?.Type.ToString() ?? "", scheme?.Scheme, scheme?.BearerFormat, scheme?.Name,
            scheme?.Type == SecuritySchemeType.ApiKey ? scheme.In.ToString().ToLowerInvariant() : null,
            Url(scheme?.OpenIdConnectUrl?.OriginalString), metadata.OfType<OpenApiOAuthFlowMetadata>().ToImmutableArray(), Reference(item));
    }

    private OpenApiOAuthFlowMetadata? Flow(string kind, OpenApiOAuthFlow? flow) =>
        flow is null ? null : new(kind, Url(flow.AuthorizationUrl?.OriginalString), Url(flow.TokenUrl?.OriginalString),
            Url(flow.RefreshUrl?.OriginalString), Ordered(flow.Scopes).Select(item => item.Key).ToImmutableArray());

    private ImmutableArray<string> Servers(IEnumerable<OpenApiServer>? servers) =>
        (servers ?? []).Select(server => Url(server.Url)).OfType<string>().ToImmutableArray();

    private string? Url(string? raw)
    {
        if (raw is null)
            return null;
        var suffix = raw.IndexOfAny(['?', '#']);
        var sanitized = suffix >= 0 ? raw[..suffix] : raw;
        var separator = sanitized.IndexOf("://", StringComparison.Ordinal);
        var authority = separator >= 0 ? separator + 3 : sanitized.StartsWith("//", StringComparison.Ordinal) ? 2 : -1;
        if (authority >= 0)
        {
            var end = sanitized.IndexOf('/', authority);
            if (end < 0)
                end = sanitized.Length;
            var at = sanitized.LastIndexOf('@', end == 0 ? 0 : end - 1);
            if (at >= authority)
                sanitized = sanitized[..authority] + sanitized[(at + 1)..];
        }
        if (sanitized != raw)
            Warn("OA_URL_REDACTED", "/servers", "URL credentials, queries, and fragments are omitted from the report.");
        return sanitized;
    }

    private T? Resolve<T>(T? item, IDictionary<string, T>? components, ReferenceType type) where T : class, IOpenApiReferenceable
    {
        if (item is null || !item.UnresolvedReference)
            return item;

        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (item.UnresolvedReference)
        {
            if (item.Reference is not { Id: { } id } reference || reference.Type != type ||
                components is null || !components.TryGetValue(id, out var target) || !visited.Add(id))
            {
                Error("OA_REFERENCE", "/components", "A reference has an incompatible type, missing target, or cyclic alias.");
                return null;
            }
            item = target;
        }
        return item;
    }

    private static string? Reference(IOpenApiReferenceable? item) =>
        item?.UnresolvedReference == true ? item.Reference?.ReferenceV3 : null;

    private static IEnumerable<KeyValuePair<string, T>> Ordered<T>(IDictionary<string, T>? items) =>
        (items ?? new Dictionary<string, T>()).OrderBy(item => item.Key, StringComparer.Ordinal);

    private void Error(string code, string path, string message) => OpenApiInputDocument.Add(diagnostics, code, path, message);
    private void Warn(string code, string path, string message) =>
        OpenApiInputDocument.Add(diagnostics, code, path, message, OpenApiDiagnosticSeverity.Warning);

    [GeneratedRegex(@"\{([^{}\s/]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex TemplateParameter();

    [GeneratedRegex(@"\A(?:[1-5](?:[0-9]{2}|XX)|default)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ResponseStatus();
}
