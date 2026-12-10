using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Endpoints;

internal static class ProjectNameRequest
{
    private const int BodyLimit = 4096;

    internal static async Task<(ProjectNameInput? Input, IResult? Error)> ReadAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        if (request.ContentLength > BodyLimit)
        {
            return (null, BodyTooLarge());
        }

        if (request.ContentLength == 0 || context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == false)
        {
            return (null, InvalidRequest());
        }

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) ||
            !mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
            (mediaType.Charset.HasValue && !mediaType.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
        {
            return (null, Problem(415, "unsupported_media_type", "Use application/json with UTF-8 encoding."));
        }

        var buffer = new byte[BodyLimit + 1];
        var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken);
        if (length > BodyLimit)
        {
            return (null, BodyTooLarge());
        }

        if (Parse(buffer.AsMemory(0, length)) is not { } input)
        {
            return (null, InvalidRequest());
        }

        return (input, null);
    }

    private static ProjectNameInput? Parse(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var json = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var fields = json.RootElement.EnumerateObject();
            if (!fields.MoveNext() || !fields.Current.NameEquals("name") ||
                fields.Current.Value.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var input = new ProjectNameInput(fields.Current.Value.GetString());
            return fields.MoveNext() ? null : input;
        }
        catch (Exception failure) when (failure is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static IResult InvalidRequest() => Problem(400, "invalid_request", "Provide a valid project name.");
    private static IResult BodyTooLarge() => Problem(413, "body_too_large", "Project requests are limited to 4 KiB.");

    internal sealed record ProjectNameInput(string? Name);
}
