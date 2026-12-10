using BolaDetector.Api.Authentication;
using BolaDetector.Api.Authorization;
using BolaDetector.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Endpoints;

internal static class ProjectMutationEndpoints
{
    internal static Task<IResult> RenameAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAntiforgery antiforgery, IAuthorizationService authorization, ChangeProject projects, CancellationToken token) =>
        ExecuteAsync(projectId, context, currentUser, antiforgery, authorization, projects, Mutation.Rename, token);

    internal static Task<IResult> ArchiveAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAntiforgery antiforgery, IAuthorizationService authorization, ChangeProject projects, CancellationToken token) =>
        ExecuteAsync(projectId, context, currentUser, antiforgery, authorization, projects, Mutation.Archive, token);

    internal static Task<IResult> RestoreAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAntiforgery antiforgery, IAuthorizationService authorization, ChangeProject projects, CancellationToken token) =>
        ExecuteAsync(projectId, context, currentUser, antiforgery, authorization, projects, Mutation.Restore, token);

    private static async Task<IResult> ExecuteAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAntiforgery antiforgery, IAuthorizationService authorization, ChangeProject projects, Mutation mutation, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            return RequireHttps();
        }

        if (currentUser.ResolveId(context.User) is not { } owner)
        {
            return Results.Challenge(authenticationSchemes: [IdentityConstants.ApplicationScheme]);
        }

        if (!await HasAntiforgeryAsync(context, antiforgery))
        {
            return InvalidAntiforgery();
        }

        if (!ProjectEndpoints.TryParseId(projectId, out var id))
        {
            return ProjectEndpoints.NotFound();
        }

        // The rename preflight checks ownership. The active-state decision and conflict come from the locked row.
        var operation = mutation == Mutation.Rename ? ProjectAccessOperation.Read : ProjectAccessOperation.ChangeLifecycle;
        var decision = await authorization.AuthorizeAsync(context.User, new ProjectAccess(id, operation, token),
            new ProjectOwnerRequirement());
        if (!decision.Succeeded)
        {
            return ProjectEndpoints.NotFound();
        }

        ProjectChangeResult result;
        if (mutation == Mutation.Rename)
        {
            var (input, error) = await ProjectNameRequest.ReadAsync(context, token);
            if (error is not null)
            {
                return error;
            }

            result = await projects.RenameAsync(owner, id, input!.Name, token);
        }
        else
        {
            if (context.Request.ContentLength > 0 ||
                await context.Request.Body.ReadAsync(new byte[1], token) != 0)
            {
                return Problem(400, "invalid_request", "This operation does not accept a request body.");
            }

            result = mutation == Mutation.Archive
                ? await projects.ArchiveAsync(owner, id, token)
                : await projects.RestoreAsync(owner, id, token);
        }

        return result.Status switch
        {
            ProjectChangeStatus.Missing => ProjectEndpoints.NotFound(),
            ProjectChangeStatus.Archived => Problem(409, "project_archived", "Archived projects cannot be renamed."),
            ProjectChangeStatus.InvalidName => ProjectNameRequest.InvalidRequest(),
            ProjectChangeStatus.Updated or ProjectChangeStatus.Unchanged when result.Project is { } project =>
                Results.Ok(ProjectDetailsResponse.From(project)),
            _ => throw new InvalidOperationException("The project mutation did not return a valid result.")
        };
    }

    private enum Mutation { Rename, Archive, Restore }
}
