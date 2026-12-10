using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure.Persistence;

namespace BolaDetector.Infrastructure;

public sealed class JsonManagedConfigurationParser : IManagedConfigurationParser
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        MaxDepth = 32,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public OpenApiMappingConfiguration ParseMapping(string json, CancellationToken token)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = Options.MaxDepth });
            var remaining = 50_000;
            JsonAuthorizationModelParser.CheckContent(document.RootElement, token, ref remaining);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                document.RootElement.EnumerateObject().Any(field =>
                    field.Name.Equals("authorizationModel", StringComparison.OrdinalIgnoreCase)))
                throw Invalid();

            var mapping = document.RootElement.Deserialize<OpenApiMappingConfiguration>(Options);
            if (mapping is null || mapping.Version != 1 || mapping.Resources.IsDefault || mapping.Relationships.IsDefault ||
                mapping.Operations.IsDefault)
                throw Invalid();

            // The HTTP version key replaces the local loader's model filename.
            return mapping with { AuthorizationModel = "project-version" };
        }
        catch (Exception failure) when (failure is JsonException or InvalidOperationException)
        {
            throw Invalid();
        }
    }

    public bool MatchesModel(string configuration, string model) => AuthorizationModelRows.Matches(configuration, model);

    private static ConfigurationValidationException Invalid() =>
        new([new("DC_MAPPING_JSON", "configuration", "A supported OpenAPI mapping object is required.")]);
}
