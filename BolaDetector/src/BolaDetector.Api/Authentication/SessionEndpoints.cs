using BolaDetector.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Authentication;

internal static class SessionEndpoints
{
    internal static void MapSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/auth");
        group.MapGet("/antiforgery", GetAntiforgery).AllowAnonymous();
        group.MapPost("/login", LoginAsync).AllowAnonymous();
        group.MapPost("/logout", LogoutAsync).RequireAuthorization();
        group.MapGet("/me", GetCurrentUserAsync)
            .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = IdentityConstants.ApplicationScheme });
    }

    private static async Task<IResult> GetCurrentUserAsync(HttpContext context, CurrentPlatformUser currentUser,
        UserManager<IdentityUser> users, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            return RequireHttps();
        }

        if (currentUser.ResolveId(context.User) is not { } id)
        {
            return AuthenticationRequired();
        }

        token.ThrowIfCancellationRequested();
        try
        {
            var user = await users.FindByIdAsync(id);
            return user is not null && string.Equals(user.Id, id, StringComparison.Ordinal)
                ? Results.Ok(new CurrentUserResponse(user.Id, user.Email, user.EmailConfirmed))
                : AuthenticationRequired();
        }
        catch (Exception failure) when (IdentityWriteFailure.IsPersistenceFailure(failure))
        {
            return Problem(503, "current_user_unavailable", "Current user information is temporarily unavailable.");
        }
    }

    private sealed record CurrentUserResponse(string Id, string? Email, bool EmailConfirmed);

    private static async Task<IResult> LoginAsync(HttpContext context, IAntiforgery antiforgery, UserManager<IdentityUser> users,
        SignInManager<IdentityUser> signIn, IOptions<IdentityOptions> identityOptions, LoginLimits limits, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            return RequireHttps();
        }

        using var addressLease = limits.AcquireAddress(context.Connection.RemoteIpAddress);
        if (!addressLease.IsAcquired)
        {
            return Throttled(context, addressLease, "login");
        }

        var (input, error) = await ReadCredentialsAsync(context, antiforgery, token);
        if (error is not null)
        {
            return error;
        }

        if (NormalizeIdentifier(input!.Email, users, identityOptions.Value.User) is not { } identifier ||
            string.IsNullOrEmpty(input.Password))
        {
            return Problem(400, "invalid_credentials_input", "Provide an email address and password.");
        }

        using var identifierLease = limits.AcquireIdentifier(identifier.Normalized);
        if (!identifierLease.IsAcquired)
        {
            return Throttled(context, identifierLease, "login");
        }

        token.ThrowIfCancellationRequested();
        try
        {
            var user = await users.FindByNameAsync(identifier.Email);
            if (user is null || !(await signIn.CheckPasswordSignInAsync(user, input.Password, lockoutOnFailure: true)).Succeeded ||
                await users.GetTwoFactorEnabledAsync(user))
            {
                return Problem(401, "invalid_credentials", "Sign-in failed.");
            }

            await signIn.SignInAsync(user, isPersistent: false);
            return Results.NoContent();
        }
        catch (Exception failure) when (IdentityWriteFailure.IsPersistenceFailure(failure))
        {
            return Problem(503, "login_unavailable", "Sign-in is temporarily unavailable.");
        }
    }

    private static async Task<IResult> LogoutAsync(HttpContext context, IAntiforgery antiforgery, SignInManager<IdentityUser> signIn)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            return RequireHttps();
        }

        if (!await HasAntiforgeryAsync(context, antiforgery))
        {
            return InvalidAntiforgery();
        }

        await signIn.SignOutAsync();
        return Results.NoContent();
    }
}
