using BolaDetector.Api.Authentication;
using BolaDetector.Application;
using Microsoft.AspNetCore.Authorization;
using static BolaDetector.Api.Authentication.AuthenticationHttp;
using static BolaDetector.Api.Endpoints.ProjectVersionAccess;

namespace BolaDetector.Api.Endpoints;

internal static class DetectionRunReadEndpoints
{
    internal const string DetailsRoute = "DetectionRunDetails";

    internal static async Task<IResult> ListAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, ReadDetectionRuns reader, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, null, token);
        if (access.Error is not null)
            return access.Error;
        if (DetectionRunPageQuery.Parse(access.Id, context.Request.Query) is not { } query)
            return Problem(400, "invalid_request", "Provide valid detection run listing parameters.");

        var page = await reader.ListAsync(access.Owner!, access.Id, query, token);
        return Results.Ok(new { page.Items, NextCursor = page.Next is { } next ? DetectionRunPageQuery.Encode(access.Id, query, next) : null });
    }

    internal static async Task<IResult> DetailsAsync(string projectId, string runId, HttpContext context,
        CurrentPlatformUser currentUser, IAuthorizationService authorization, ReadDetectionRuns reader, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, null, token);
        if (access.Error is not null)
            return access.Error;
        if (!ProjectEndpoints.TryParseId(runId, out var id) ||
            await reader.DetailsAsync(access.Owner!, access.Id, id, token) is not { } run)
            return Problem(404, "run_not_found", "Detection run not found.");

        return Results.Ok(run);
    }
}
