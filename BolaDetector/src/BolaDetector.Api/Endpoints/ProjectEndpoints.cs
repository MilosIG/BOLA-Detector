using BolaDetector.Application;
using Microsoft.AspNetCore.Identity;
using System.Security.Claims;
namespace BolaDetector.Api.Endpoints;

public static class ProjectEndpoints
{
    public static IEndpointRouteBuilder MapProjectEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/projects", async (ClaimsPrincipal principal, UserManager<IdentityUser> users,
            IApiProjectReader projects, CancellationToken ct) =>
        {
            var ownerId = users.GetUserId(principal);
            if (string.IsNullOrWhiteSpace(ownerId))
            {
                return Results.Forbid();
            }

            return Results.Ok(await projects.ReadAsync(ownerId, ct));
        }).RequireAuthorization();
        return endpoints;
    }
}
