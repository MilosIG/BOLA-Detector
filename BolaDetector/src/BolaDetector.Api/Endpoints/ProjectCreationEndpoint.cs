using BolaDetector.Api.Authentication;
using BolaDetector.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Endpoints;

internal static class ProjectCreationEndpoint
{
    internal static async Task<IResult> CreateAsync(HttpContext context, CurrentPlatformUser currentUser,
        IAntiforgery antiforgery, CreateProject create, LinkGenerator links, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            return RequireHttps();
        }

        if (currentUser.ResolveId(context.User) is not { } ownerId)
        {
            return Results.Challenge(authenticationSchemes: [IdentityConstants.ApplicationScheme]);
        }

        if (!await HasAntiforgeryAsync(context, antiforgery))
        {
            return InvalidAntiforgery();
        }

        var (input, error) = await ProjectNameRequest.ReadAsync(context, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        try
        {
            var project = await create.ExecuteAsync(ownerId, input!.Name, cancellationToken);
            if (project is null)
            {
                return ProjectNameRequest.InvalidRequest();
            }

            var location = links.GetPathByName(context, ProjectEndpoints.DetailsRoute, new { projectId = project.Id })
                ?? throw new InvalidOperationException("The project details route is unavailable.");
            return Results.Created(location, new ProjectDetailsResponse(project.Id, project.Name, project.CreatedAt, null));
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Challenge(authenticationSchemes: [IdentityConstants.ApplicationScheme]);
        }
    }
}
