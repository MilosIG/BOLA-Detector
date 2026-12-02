using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BolaDetector.Infrastructure;

internal static class EvidenceJson
{
    public static JsonNode? Parse(string content, bool normalizeScalars = false)
    {
        var value = JsonNode.Parse(content);
        return Prepare(value, normalizeScalars);
    }

    // Materialize every object so duplicate keys make the document unusable as evidence.
    private static JsonNode? Prepare(JsonNode? node, bool normalizeScalars)
    {
        if (node is JsonObject obj)
        {
            foreach (var property in obj.ToArray())
            {
                var prepared = Prepare(property.Value, normalizeScalars);
                if (!ReferenceEquals(property.Value, prepared))
                    obj[property.Key] = prepared;
            }
        }
        else if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                var element = array[index];
                var prepared = Prepare(element, normalizeScalars);
                if (!ReferenceEquals(element, prepared))
                    array[index] = prepared;
            }
        }
        else if (normalizeScalars && node is JsonValue scalar && scalar.TryGetValue<JsonElement>(out var jsonElement))
        {
            if (jsonElement.ValueKind == JsonValueKind.Number)
                return JsonNode.Parse(NormalizeNumber(jsonElement.GetRawText()));
            if (jsonElement.ValueKind == JsonValueKind.String)
                return JsonValue.Create(jsonElement.GetString());
        }

        return node;
    }

    // Use a decimal coefficient and exponent with no rounding or expansion of large exponents.
    private static string NormalizeNumber(string literal)
    {
        var sign = literal[0] == '-' ? "-" : "";
        var exponentStart = literal.IndexOfAny(['e', 'E']);
        var mantissa = exponentStart < 0 ? literal.AsSpan(sign.Length) : literal.AsSpan(sign.Length, exponentStart - sign.Length);
        var decimalPoint = mantissa.IndexOf('.');
        var fractionLength = decimalPoint < 0 ? 0 : mantissa.Length - decimalPoint - 1;
        var digits = mantissa.ToString().Replace(".", "", StringComparison.Ordinal).TrimStart('0');
        if (digits.Length == 0)
            return "0";

        var significant = digits.TrimEnd('0');
        var exponent = exponentStart < 0 ? BigInteger.Zero :
            BigInteger.Parse(literal.AsSpan(exponentStart + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        exponent += digits.Length - significant.Length - fractionLength;
        return sign + significant + "e" + exponent.ToString(CultureInfo.InvariantCulture);
    }
}
