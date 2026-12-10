using System.Security.Claims;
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
        if (claims is not [{ Value: { Length: > 0 and <= 255 } id }] ||
            string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl))
        {
            return null;
        }

        return id;
    }
}
