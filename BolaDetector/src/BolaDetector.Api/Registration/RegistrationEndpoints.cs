using System.Globalization;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BolaDetector.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace BolaDetector.Api.Registration;

internal static class RegistrationEndpoints
{
    private const int BodyLimit = 4096;
    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };

    private static readonly HashSet<string> BlockedPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "passwordpassword", "password123456789", "123456789012345", "1234567890123456",
        "qwertyuiopasdfgh", "letmeinletmeinletmein", "correcthorsebatterystaple",
        "iloveyouiloveyou", "adminadminadmin", "passwordpasswordpassword",
        "qwertyqwertyqwerty", "changemechangeme"
    };

    internal static void MapRegistrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/auth");
        group.MapGet("/antiforgery", GetAntiforgery).AllowAnonymous();
        group.MapPost("/register", RegisterAsync).AllowAnonymous();
    }

    private static IResult GetAntiforgery(HttpContext context, IAntiforgery antiforgery)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            return Problem(400, "https_required", "Use HTTPS.");
        }

        return Results.Ok(new AntiforgeryResponse(antiforgery.GetAndStoreTokens(context).RequestToken!));
    }

    private static async Task<IResult> RegisterAsync(HttpContext context, IAntiforgery antiforgery,
        UserManager<IdentityUser> users, IOptions<IdentityOptions> identityOptions, RegistrationLimits limits, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        var request = context.Request;
        if (!request.IsHttps)
        {
            return Problem(400, "https_required", "Use HTTPS.");
        }

        using var addressLease = limits.AcquireAddress(context.Connection.RemoteIpAddress);
        if (!addressLease.IsAcquired)
        {
            return Throttled(context, addressLease);
        }

        if (request.ContentLength > BodyLimit)
        {
            return BodyTooLarge();
        }

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) ||
            !mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
            (mediaType.Charset.HasValue && !mediaType.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
        {
            return request.ContentLength == 0
                ? Problem(400, "invalid_body", "Provide a JSON registration request.")
                : Problem(415, "unsupported_media_type", "Use application/json with UTF-8 encoding.");
        }

        if (!request.Headers.ContainsKey(RegistrationServices.AntiforgeryHeader) ||
            !await antiforgery.IsRequestValidAsync(context))
        {
            return Problem(400, "invalid_antiforgery", "A valid antiforgery token is required.");
        }

        var body = new byte[BodyLimit + 1];
        var length = await request.Body.ReadAtLeastAsync(body, body.Length, false, token);
        if (length > BodyLimit)
        {
            return BodyTooLarge();
        }

        RegisterRequest? input;
        try
        {
            input = JsonSerializer.Deserialize<RegisterRequest>(body.AsSpan(0, length), RequestJson);
        }
        catch (JsonException)
        {
            return Problem(400, "invalid_body", "Provide a valid JSON registration request.");
        }

        if (input is null)
        {
            return Problem(400, "invalid_body", "Provide a JSON registration request.");
        }

        var email = input.Email?.Trim();
        var normalized = users.NormalizeName(email);
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 ||
            !MailAddress.TryCreate(email, out var address) || address.Address != email ||
            (identityOptions.Value.User.AllowedUserNameCharacters is { Length: > 0 } allowed &&
             email.Any(character => !allowed.Contains(character))) ||
            normalized is null || normalized.Length > 256 || users.NormalizeEmail(email) != normalized)
        {
            return Problem(400, "invalid_email", "Provide a supported email address.");
        }

        var password = input.Password;
        if (string.IsNullOrWhiteSpace(password) || password.EnumerateRunes().Count() is < 15 or > 128 ||
            BlockedPasswords.Contains(password))
        {
            return Problem(400, "invalid_password", "Use a passphrase of 15 to 128 characters that is not on the password blocklist.");
        }

        using var identifierLease = limits.AcquireIdentifier(normalized);
        if (!identifierLease.IsAcquired)
        {
            return Throttled(context, identifierLease);
        }

        token.ThrowIfCancellationRequested();
        try
        {
            var result = await users.CreateAsync(new IdentityUser { UserName = email, Email = email }, password);
            if (result.Succeeded || result.Errors.All(error => error.Code is
                nameof(IdentityErrorDescriber.DuplicateUserName) or nameof(IdentityErrorDescriber.DuplicateEmail)))
            {
                return Acknowledged();
            }

            return Problem(400, "invalid_registration", "The registration details did not meet account requirements.");
        }
        catch (Exception failure) when (IdentityWriteFailure.IsUsernameCollision(failure))
        {
            return Acknowledged();
        }
        catch (Exception failure) when (IdentityWriteFailure.IsPersistenceFailure(failure))
        {
            return Problem(503, "registration_unavailable", "Registration is temporarily unavailable.");
        }
    }

    private static IResult Acknowledged() => Results.Json(new RegistrationResponse("Registration request accepted."),
        statusCode: StatusCodes.Status202Accepted);

    private static IResult BodyTooLarge() => Problem(413, "body_too_large", "Registration requests are limited to 4 KiB.");

    private static IResult Throttled(HttpContext context, RateLimitLease lease)
    {
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        return Problem(429, "registration_throttled", "Too many registration requests.");
    }

    private static IResult Problem(int status, string code, string title) =>
        Results.Problem(title: title, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });

    private sealed record RegisterRequest(string? Email, string? Password);
    private sealed record RegistrationResponse(string Message);
    private sealed record AntiforgeryResponse(string RequestToken);
}
