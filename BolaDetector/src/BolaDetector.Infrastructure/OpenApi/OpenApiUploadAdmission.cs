using SharpYaml.Serialization;

namespace BolaDetector.Infrastructure;

internal static class OpenApiUploadAdmission
{
    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passphrase", "apikey", "xapikey", "accesstoken", "refreshtoken", "clientsecret",
        "privatekey", "authorization", "cookie", "setcookie", "credential", "secret"
    };

    internal static bool ContainsSensitiveContent(YamlNode node, CancellationToken token, bool sensitiveField = false)
    {
        token.ThrowIfCancellationRequested();
        return node switch
        {
            YamlScalarNode { Value: { } text } => IsSensitive(text, sensitiveField),
            YamlSequenceNode sequence => sequence.Children.Any(child => ContainsSensitiveContent(child, token, sensitiveField)),
            YamlMappingNode mapping => mapping.Children.Any(pair =>
                ContainsSensitiveContent(pair.Value, token, IsSensitiveKey(pair.Key) ||
                    (sensitiveField && pair.Key is YamlScalarNode { Value: "example" or "examples" or "default" }))),
            _ => false
        };
    }

    private static bool IsSensitiveKey(YamlNode node) => node is YamlScalarNode { Value: { } key } &&
        (string.Equals(key, "x-private", StringComparison.OrdinalIgnoreCase) || SensitiveKeys.Contains(Normalize(key)));

    private static bool IsSensitive(string value, bool sensitiveField)
    {
        var text = value.Trim();
        if (text.Length == 0)
        {
            return false;
        }

        if (sensitiveField || text.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase) ||
            (text.Contains("-----BEGIN ", StringComparison.Ordinal) && text.Contains("PRIVATE KEY-----", StringComparison.Ordinal)))
        {
            return true;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            (uri.UserInfo.Length != 0 || uri.Query.TrimStart('?').Split('&').Any(parameter =>
            {
                var pair = parameter.Split('=', 2);
                return pair.Length == 2 && pair[1].Length != 0 &&
                    SensitiveKeys.Contains(Normalize(Uri.UnescapeDataString(pair[0])));
            }));
    }

    private static string Normalize(string name) =>
        name.Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal);
}
