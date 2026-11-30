using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BolaDetector.Application;

namespace BolaDetector.Infrastructure;

public sealed partial class JsonOpenApiMappingLoader : IOpenApiMappingLoader
{
    private const int MaximumBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public async Task<(OpenApiMappingConfiguration Mapping, ValidatedDetectionConfiguration Model)> LoadAsync(string path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mappingPath = LocalPath(path, "$");
        var text = await ReadAsync(mappingPath, "$", cancellationToken);
        OpenApiMappingConfiguration mapping;
        try
        {
            mapping = JsonSerializer.Deserialize<OpenApiMappingConfiguration>(text, Options)
                ?? throw Invalid("OM_JSON", "$", "A JSON mapping object is required.");
        }
        catch (JsonException)
        {
            throw Invalid("OM_JSON", "$", "The mapping contains an unknown field, invalid value, or invalid JSON shape.");
        }

        if (mapping.Version != 1)
            throw Invalid("OM_VERSION", "version", "Only mapping version 1 is supported.");
        if (mapping.AuthorizationModel is null || !LocalModelName().IsMatch(mapping.AuthorizationModel))
            throw Invalid("OM_MODEL_PATH", "authorizationModel", "Reference a JSON model filename in the mapping directory.");

        var modelPath = Path.Combine(Path.GetDirectoryName(mappingPath)!, mapping.AuthorizationModel);
        var modelText = await ReadAsync(modelPath, "authorizationModel", cancellationToken);
        try
        {
            var model = ValidatedDetectionConfiguration.Create(JsonDetectionConfigurationLoader.ParseConfiguration(modelText));
            return (mapping, model);
        }
        catch (ConfigurationValidationException error)
        {
            throw new ConfigurationValidationException(error.Errors.Select(item =>
                item with { Path = "authorizationModel." + item.Path }));
        }
    }

    private static string LocalPath(string path, string location)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith("//", StringComparison.Ordinal) ||
                path.StartsWith(@"\\", StringComparison.Ordinal) || path.AsSpan(OperatingSystem.IsWindows() && path.Length >= 2 &&
                    path[1] == ':' ? 2 : 0).Contains(':'))
                throw Invalid("OM_FILE", location, "A local JSON path is required.");
            var full = Path.GetFullPath(path);
            if (!Path.GetExtension(full).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(@"\\", StringComparison.Ordinal) ||
                (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Network))
                throw Invalid("OM_FILE", location, "A local JSON path is required.");
            return full;
        }
        catch (Exception error) when (error is not ConfigurationValidationException && error is (ArgumentException or NotSupportedException or IOException))
        {
            throw Invalid("OM_FILE", location, "A local JSON path is required.");
        }
    }

    private static async Task<string> ReadAsync(string path, string location, CancellationToken token)
    {
        try
        {
            for (var entry = path; entry is not null; entry = Path.GetDirectoryName(entry))
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    throw Invalid("OM_FILE", location, "Symbolic links and filesystem reparse points are disabled.");

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > MaximumBytes)
                throw Invalid("OM_LIMIT", location, "Each configuration file is limited to 1 MiB.");
            var bytes = new byte[MaximumBytes + 1];
            var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token);
            if (count > MaximumBytes)
                throw Invalid("OM_LIMIT", location, "Each configuration file is limited to 1 MiB.");
            var offset = bytes.AsSpan(0, count).StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
            var text = Utf8.GetString(bytes, offset, count - offset);
            using var document = JsonDocument.Parse(text);
            CheckUniqueKeys(document.RootElement, location, token);
            return text;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Invalid("OM_FILE", location, "The configuration file could not be read.");
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        {
            throw Invalid("OM_JSON", location, "The configuration requires well-formed UTF-8 JSON.");
        }
    }

    private static void CheckUniqueKeys(JsonElement input, string location, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (input.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in input.EnumerateObject())
            {
                if (!keys.Add(property.Name))
                    throw Invalid("OM_DUPLICATE_PROPERTY", location, "Object property names must be unique.");
                CheckUniqueKeys(property.Value, location, token);
            }
        }
        else if (input.ValueKind == JsonValueKind.Array)
            foreach (var item in input.EnumerateArray())
                CheckUniqueKeys(item, location, token);
    }

    private static ConfigurationValidationException Invalid(string code, string path, string message) =>
        new([new(code, path, message)]);

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\.json\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LocalModelName();
}
