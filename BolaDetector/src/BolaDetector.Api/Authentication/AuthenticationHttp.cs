using System.Globalization;
using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.Net.Http.Headers;

namespace BolaDetector.Api.Authentication;

internal static class AuthenticationHttp
{
    internal const string AntiforgeryHeader = "X-CSRF-TOKEN";
    private const int BodyLimit = 4096;
    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };

    internal static IResult GetAntiforgery(HttpContext context, IAntiforgery antiforgery)
    {
        context.Response.Headers.CacheControl = "no-store";
        return context.Request.IsHttps
            ? Results.Ok(new AntiforgeryResponse(antiforgery.GetAndStoreTokens(context).RequestToken!))
            : RequireHttps();
    }

    internal static async ValueTask<bool> HasAntiforgeryAsync(HttpContext context, IAntiforgery antiforgery) =>
        context.Request.Headers.ContainsKey(AntiforgeryHeader) && await antiforgery.IsRequestValidAsync(context);

    internal static async Task<(CredentialsRequest? Input, IResult? Error)> ReadCredentialsAsync(
        HttpContext context, IAntiforgery antiforgery, CancellationToken token)
    {
        var request = context.Request;
        if (request.ContentLength > BodyLimit)
        {
            return (null, BodyTooLarge());
        }

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) ||
            !mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
            (mediaType.Charset.HasValue && !mediaType.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
        {
            return (null, request.ContentLength == 0
                ? InvalidBody()
                : Problem(415, "unsupported_media_type", "Use application/json with UTF-8 encoding."));
        }

        if (!await HasAntiforgeryAsync(context, antiforgery))
        {
            return (null, InvalidAntiforgery());
        }

        var body = new byte[BodyLimit + 1];
        var length = await request.Body.ReadAtLeastAsync(body, body.Length, false, token);
        if (length > BodyLimit)
        {
            return (null, BodyTooLarge());
        }

        try
        {
            return JsonSerializer.Deserialize<CredentialsRequest>(body.AsSpan(0, length), RequestJson) is { } input
                ? (input, null)
                : (null, InvalidBody());
        }
        catch (JsonException)
        {
            return (null, InvalidBody());
        }
    }

    internal static (string Email, string Normalized)? NormalizeIdentifier(string? value, UserManager<IdentityUser> users, UserOptions options)
    {
        var email = value?.Trim();
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 ||
            !MailAddress.TryCreate(email, out var address) || address.Address != email ||
            (options.AllowedUserNameCharacters is { Length: > 0 } allowed &&
             email.Any(character => !allowed.Contains(character))) ||
            users.NormalizeName(email) is not { Length: <= 256 } normalized || users.NormalizeEmail(email) != normalized)
        {
            return null;
        }

        return (email, normalized);
    }

    internal static IResult RequireHttps() => Problem(400, "https_required", "Use HTTPS.");
    internal static IResult AuthenticationRequired() => Problem(401, "authentication_required", "Authentication is required.");
    internal static IResult InvalidAntiforgery() => Problem(400, "invalid_antiforgery", "A valid antiforgery token is required.");
    internal static IResult InvalidEmail() => Problem(400, "invalid_email", "Provide a supported email address.");
    private static IResult InvalidBody() => Problem(400, "invalid_body", "Provide a valid JSON credentials request.");
    private static IResult BodyTooLarge() => Problem(413, "body_too_large", "Credentials requests are limited to 4 KiB.");

    internal static IResult Throttled(HttpContext context, RateLimitLease lease, string operation)
    {
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        return Problem(429, operation + "_throttled", "Too many requests.");
    }

    internal static IResult Problem(int status, string code, string title) =>
        Results.Problem(title: title, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });

    internal sealed record CredentialsRequest(string? Email, string? Password);
    private sealed record AntiforgeryResponse(string RequestToken);
}
