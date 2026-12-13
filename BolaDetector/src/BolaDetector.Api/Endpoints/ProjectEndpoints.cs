using BolaDetector.Api.Authentication;
using BolaDetector.Api.Authorization;
using BolaDetector.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using System.Security.Claims;
namespace BolaDetector.Api.Endpoints;

public static class ProjectEndpoints
{
    internal const string DetailsRoute = "ProjectDetails";

    public static IEndpointRouteBuilder MapProjectEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var projects = endpoints.MapGroup("/api/projects")
            .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = IdentityConstants.ApplicationScheme });
        projects.MapGet("", ReadProjectsAsync);
        projects.MapPost("", ProjectCreationEndpoint.CreateAsync);
        projects.MapGet("/{projectId}", ReadDetailsAsync).WithName(DetailsRoute);
        projects.MapPatch("/{projectId}", ProjectMutationEndpoints.RenameAsync);
        projects.MapPost("/{projectId}/archive", ProjectMutationEndpoints.ArchiveAsync);
        projects.MapPost("/{projectId}/restore", ProjectMutationEndpoints.RestoreAsync);
        projects.MapOpenApiSpecs();
        projects.MapAuthorizationModels();
        projects.MapDetectionConfigurations();
        projects.MapPost("/{projectId}/detection-runs", DetectionRunCreationEndpoint.CreateAsync);
        projects.MapPost("/{projectId}/detection-runs/{runId}/cancel", DetectionRunCancellationEndpoint.CancelAsync);
        projects.MapGet("/{projectId}/detection-runs", DetectionRunReadEndpoints.ListAsync);
        projects.MapGet("/{projectId}/detection-runs/{runId}", DetectionRunReadEndpoints.DetailsAsync)
            .WithName(DetectionRunReadEndpoints.DetailsRoute);
        return endpoints;
    }

    private static async Task<IResult> ReadProjectsAsync(HttpContext context, ClaimsPrincipal principal,
        CurrentPlatformUser currentUser, IApiProjectReader legacy, ReadManagedProjects managed, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (currentUser.ResolveId(principal) is not { } ownerId)
        {
            return Results.Challenge(authenticationSchemes: [IdentityConstants.ApplicationScheme]);
        }

        if (!context.Request.Query.ContainsKey("view"))
        {
            return Results.Ok(await legacy.ReadAsync(ownerId, cancellationToken));
        }

        if (ProjectManagementQuery.Parse(context.Request.Query) is not { } query)
        {
            return AuthenticationHttp.Problem(400, "invalid_request", "Provide valid project listing parameters.");
        }

        var page = await managed.ExecuteAsync(ownerId, query, cancellationToken);
        return Results.Ok(new ProjectPageResponse(page.Items.Select(ProjectDetailsResponse.From).ToArray(),
            page.Next is { } next ? ProjectManagementQuery.Encode(next, query.State) : null));
    }

    private static async Task<IResult> ReadDetailsAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (currentUser.ResolveId(context.User) is null)
        {
            return Results.Challenge(authenticationSchemes: [IdentityConstants.ApplicationScheme]);
        }

        if (TryParseId(projectId, out var id))
        {
            var resource = new ProjectDetailsAccess(id, cancellationToken);
            var decision = await authorization.AuthorizeAsync(context.User, resource, new ProjectOwnerRequirement());
            if (decision.Succeeded && resource.Details is { } details)
            {
                return Results.Ok(ProjectDetailsResponse.From(details));
            }
        }

        return NotFound();
    }

    internal static bool TryParseId(string value, out Guid id) =>
        Guid.TryParseExact(value, "D", out id) && value.Length == 36 && id != Guid.Empty;

    internal static IResult NotFound() => AuthenticationHttp.Problem(404, "project_not_found", "Project not found.");

    private sealed record ProjectPageResponse(IReadOnlyList<ProjectDetailsResponse> Items, string? NextCursor);
}

internal sealed record ProjectDetailsResponse(Guid Id, string Name, DateTime CreatedAt, DateTime? ArchivedAt)
{
    internal static ProjectDetailsResponse From(ProjectDetails project) =>
        new(project.Id, project.Name, project.CreatedAt, project.ArchivedAt);
}
