using BolaDetector.Api.Authentication;
using BolaDetector.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace BolaDetector.Api.Authorization;

public sealed class ProjectOwnerRequirement : IAuthorizationRequirement;

// The selector carries no ownership or lifecycle facts. The handler resolves those from storage.
public sealed record ProjectAccess(Guid ProjectId, ProjectAccessOperation Operation, CancellationToken CancellationToken = default);

public enum ProjectAccessOperation
{
    Read = 1,
    Append = 2
}

internal sealed class ProjectOwnerHandler(CurrentPlatformUser currentUser, IProjectAccessReader projects)
    : AuthorizationHandler<ProjectOwnerRequirement, ProjectAccess>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context,
        ProjectOwnerRequirement requirement, ProjectAccess resource)
    {
        if (resource.ProjectId == Guid.Empty ||
            resource.Operation is not (ProjectAccessOperation.Read or ProjectAccessOperation.Append) ||
            context.User.Identity?.AuthenticationType != IdentityConstants.ApplicationScheme ||
            currentUser.ResolveId(context.User) is not { } ownerId)
        {
            return;
        }

        var project = await projects.FindOwnedAsync(ownerId, resource.ProjectId, resource.CancellationToken);
        if (project?.ProjectId == resource.ProjectId &&
            (resource.Operation == ProjectAccessOperation.Read || !project.IsArchived))
        {
            context.Succeed(requirement);
        }
    }
}
