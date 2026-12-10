using BolaDetector.Api.Authentication;
using BolaDetector.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace BolaDetector.Api.Authorization;

public sealed class ProjectOwnerRequirement : IAuthorizationRequirement;

// The selector carries no ownership or lifecycle facts. The handler resolves those from storage.
public record ProjectAccess(Guid ProjectId, ProjectAccessOperation Operation, CancellationToken CancellationToken = default);

internal sealed record ProjectDetailsAccess(Guid Id, CancellationToken Token) : ProjectAccess(Id, ProjectAccessOperation.Read, Token)
{
    internal ProjectDetails? Details { get; set; }
}

public enum ProjectAccessOperation
{
    Read = 1,
    Append = 2,
    ChangeLifecycle = 3
}

internal sealed class ProjectOwnerHandler(CurrentPlatformUser currentUser, IProjectAccessReader projects, IManagedProjectReader managedProjects)
    : AuthorizationHandler<ProjectOwnerRequirement, ProjectAccess>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context,
        ProjectOwnerRequirement requirement, ProjectAccess resource)
    {
        if (resource.ProjectId == Guid.Empty ||
            resource.Operation is not (ProjectAccessOperation.Read or ProjectAccessOperation.Append or ProjectAccessOperation.ChangeLifecycle) ||
            context.User.Identity?.AuthenticationType != IdentityConstants.ApplicationScheme ||
            currentUser.ResolveId(context.User) is not { } ownerId)
        {
            return;
        }

        if (resource is ProjectDetailsAccess detailsAccess)
        {
            var details = await managedProjects.FindDetailsAsync(ownerId, resource.ProjectId, resource.CancellationToken);
            if (details?.Id == resource.ProjectId &&
                (resource.Operation != ProjectAccessOperation.Append || details.ArchivedAt is null))
            {
                detailsAccess.Details = details;
                context.Succeed(requirement);
            }

            return;
        }

        var project = await projects.FindOwnedAsync(ownerId, resource.ProjectId, resource.CancellationToken);
        if (project?.ProjectId == resource.ProjectId &&
            (resource.Operation != ProjectAccessOperation.Append || !project.IsArchived))
        {
            context.Succeed(requirement);
        }
    }
}
