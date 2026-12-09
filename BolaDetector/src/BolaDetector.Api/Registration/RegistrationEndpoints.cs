using System.Text;
using BolaDetector.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Registration;

internal static class RegistrationEndpoints
{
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
        group.MapPost("/register", RegisterAsync).AllowAnonymous();
    }

    private static async Task<IResult> RegisterAsync(HttpContext context, IAntiforgery antiforgery,
        UserManager<IdentityUser> users, IOptions<IdentityOptions> identityOptions, RegistrationLimits limits, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            return RequireHttps();
        }

        using var addressLease = limits.AcquireAddress(context.Connection.RemoteIpAddress);
        if (!addressLease.IsAcquired)
        {
            return Throttled(context, addressLease, "registration");
        }

        var (input, error) = await ReadCredentialsAsync(context, antiforgery, token);
        if (error is not null)
        {
            return error;
        }

        if (NormalizeIdentifier(input!.Email, users, identityOptions.Value.User) is not { } identifier)
        {
            return InvalidEmail();
        }

        var password = input.Password;
        if (string.IsNullOrWhiteSpace(password) || password.EnumerateRunes().Count() is < 15 or > 128 ||
            BlockedPasswords.Contains(password))
        {
            return Problem(400, "invalid_password", "Use a passphrase of 15 to 128 characters that is not on the password blocklist.");
        }

        using var identifierLease = limits.AcquireIdentifier(identifier.Normalized);
        if (!identifierLease.IsAcquired)
        {
            return Throttled(context, identifierLease, "registration");
        }

        token.ThrowIfCancellationRequested();
        try
        {
            var result = await users.CreateAsync(new IdentityUser { UserName = identifier.Email, Email = identifier.Email }, password);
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

    private sealed record RegistrationResponse(string Message);
}
