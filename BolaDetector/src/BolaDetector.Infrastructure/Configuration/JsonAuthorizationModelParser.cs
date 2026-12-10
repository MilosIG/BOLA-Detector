using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;

namespace BolaDetector.Infrastructure;

public sealed class JsonAuthorizationModelParser : IAuthorizationModelParser
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        MaxDepth = 32
    };

    public ValidatedDetectionConfiguration Parse(string model, CancellationToken cancellationToken)
    {
        try
        {
            using var json = JsonDocument.Parse(model, new JsonDocumentOptions { MaxDepth = Options.MaxDepth });
            var remaining = 50_000;
            CheckContent(json.RootElement, cancellationToken, ref remaining);
            var input = JsonDetectionConfigurationLoader.ParseObject(json.RootElement, Options);
            var result = ValidatedDetectionConfiguration.Create(input);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception failure) when (failure is JsonException or InvalidOperationException)
        {
            throw Invalid("CFG_INVALID_JSON", "The model requires well-formed JSON values.");
        }
    }

    internal static void CheckContent(JsonElement node, CancellationToken token, ref int remaining)
    {
        token.ThrowIfCancellationRequested();
        if (--remaining < 0 || (node.ValueKind == JsonValueKind.Array && node.GetArrayLength() > 4096))
        {
            throw Invalid("AM_LIMIT", "The model exceeds the supported collection or node limit.");
        }

        if (node.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in node.EnumerateObject())
            {
                if (!keys.Add(property.Name))
                {
                    throw Invalid("AM_DUPLICATE_PROPERTY", "Model property names must be unique.");
                }

                CheckContent(property.Value, token, ref remaining);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var value in node.EnumerateArray())
            {
                CheckContent(value, token, ref remaining);
            }
        }
        else if (node.ValueKind == JsonValueKind.String && node.GetString() is { } text)
        {
            var value = text.Trim();
            if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase) ||
                value.Contains("PRIVATE KEY-----", StringComparison.Ordinal) ||
                (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.UserInfo.Length != 0) ||
                (value.Contains("password=", StringComparison.OrdinalIgnoreCase) && value.Contains(';')))
            {
                throw Invalid("AM_SENSITIVE_CONTENT", "Use symbolic credential references and remove embedded secrets.");
            }
        }
    }

    private static ConfigurationValidationException Invalid(string code, string message) => new([new(code, "model", message)]);
}
