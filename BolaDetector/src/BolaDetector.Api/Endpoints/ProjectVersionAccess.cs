using System.Globalization;
using BolaDetector.Api.Authentication;
using BolaDetector.Api.Authorization;
using BolaDetector.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Endpoints;

internal static class ProjectVersionAccess
{
    internal static async Task<(Guid Id, string? Owner, IResult? Error)> ResolveAsync(string projectId, HttpContext context,
        CurrentPlatformUser currentUser, IAuthorizationService authorization, IAntiforgery? antiforgery, CancellationToken token, IResult? archivedError = null)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            return (default, null, RequireHttps());
        }

        if (currentUser.ResolveId(context.User) is not { } owner)
        {
            return (default, null, Results.Challenge(authenticationSchemes: [IdentityConstants.ApplicationScheme]));
        }

        if (antiforgery is not null && !await HasAntiforgeryAsync(context, antiforgery))
        {
            return (default, null, InvalidAntiforgery());
        }

        if (!ProjectEndpoints.TryParseId(projectId, out var id))
        {
            return (default, null, ProjectEndpoints.NotFound());
        }

        // Ownership before admission, then the writer makes the authoritative active-state decision under the lock.
        ProjectAccess resource = antiforgery is not null
            ? new ProjectDetailsAccess(id, token)
            : new ProjectAccess(id, ProjectAccessOperation.Read, token);
        if (!(await authorization.AuthorizeAsync(context.User, resource, new ProjectOwnerRequirement())).Succeeded)
        {
            return (default, null, ProjectEndpoints.NotFound());
        }

        return resource is ProjectDetailsAccess { Details.ArchivedAt: not null }
            ? (default, null, archivedError ?? Problem(409, "project_archived", "This project is archived."))
            : (id, owner, null);
    }

    internal static bool TryVersion(string? value, out uint version) =>
        uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version != 0;

    internal static bool TryReadPage(IQueryCollection query, out int limit, out uint? before)
    {
        limit = ProjectPageQuery.DefaultLimit;
        before = null;
        if (query.Any(entry => entry.Value.Count != 1 ||
            (!string.Equals(entry.Key, "limit", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(entry.Key, "beforeVersion", StringComparison.OrdinalIgnoreCase))) ||
            (query.TryGetValue("limit", out var size) &&
             (!int.TryParse(size[0], NumberStyles.None, CultureInfo.InvariantCulture, out limit) ||
              limit is < 1 or > ProjectPageQuery.MaximumLimit)))
        {
            return false;
        }

        if (query.TryGetValue("beforeVersion", out var boundary))
        {
            if (!TryVersion(boundary[0], out var number))
            {
                return false;
            }

            before = number;
        }

        return true;
    }
}
