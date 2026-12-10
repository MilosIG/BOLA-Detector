using System.Security.Claims;
using BolaDetector.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace BolaDetector.Api.Authentication;

internal sealed class CurrentPlatformUser(IOptions<IdentityOptions> options)
{
    internal string? ResolveId(ClaimsPrincipal principal)
    {
        if (principal.Identity is not ClaimsIdentity { IsAuthenticated: true } identity)
        {
            return null;
        }

        var claims = identity.FindAll(options.Value.ClaimsIdentity.UserIdClaimType).Take(2).ToArray();
        // Preserve the opaque Identity key and reject ambiguous claims or malformed keys.
        if (claims is not [{ Value: var id }] || !PlatformUserId.IsValid(id))
        {
            return null;
        }

        return id;
    }
}
