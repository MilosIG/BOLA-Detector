using BolaDetector.Api.Authentication;
using BolaDetector.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using System.Security.Claims;
namespace BolaDetector.Api.Endpoints;

public static class ProjectEndpoints
{
    public static IEndpointRouteBuilder MapProjectEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/projects", async (HttpContext context, ClaimsPrincipal principal, CurrentPlatformUser currentUser,
            IApiProjectReader projects, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var ownerId = currentUser.ResolveId(principal);
            if (ownerId is null)
            {
                return Results.Challenge(authenticationSchemes: [IdentityConstants.ApplicationScheme]);
            }

            return Results.Ok(await projects.ReadAsync(ownerId, ct));
        }).RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = IdentityConstants.ApplicationScheme });
        endpoints.MapPost("/api/projects", ProjectCreationEndpoint.CreateAsync)
            .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = IdentityConstants.ApplicationScheme });
        return endpoints;
    }
}
