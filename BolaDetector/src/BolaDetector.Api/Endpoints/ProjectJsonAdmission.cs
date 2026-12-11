using System.Text;
using System.Text.Json;
using Microsoft.Net.Http.Headers;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Endpoints;

internal static class ProjectJsonAdmission
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static async Task<(T? Input, IResult? Error)> ReadAsync<T>(HttpRequest request, int maximumBytes,
        Func<JsonElement, T?> read, Func<IResult> invalid, CancellationToken token,
        string sizeLimitMessage = "The request exceeds the 1 MiB limit.") where T : class
    {
        if (request.ContentLength > maximumBytes)
            return (null, Problem(413, "body_too_large", sizeLimitMessage));

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) ||
            !mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
            (mediaType.Charset.HasValue && !mediaType.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
            return (null, request.ContentLength == 0 ? invalid() :
                Problem(415, "unsupported_media_type", "Use UTF-8 application/json."));

        var capacity = (int)(request.ContentLength ?? maximumBytes);
        var bytes = new byte[capacity + 1];
        var length = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, token);
        if (length > capacity)
            return (null, Problem(413, "body_too_large", sizeLimitMessage));

        try
        {
            using var document = JsonDocument.Parse(Utf8.GetString(bytes, 0, length), new JsonDocumentOptions { MaxDepth = 33 });
            var input = document.RootElement.ValueKind == JsonValueKind.Object ? read(document.RootElement) : null;
            return input is null ? (null, invalid()) : (input, null);
        }
        catch (Exception failure) when (failure is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            return (null, invalid());
        }
    }
}
