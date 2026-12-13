using BolaDetector.Api.Authentication;
using BolaDetector.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Endpoints;

internal static class DetectionRunCancellationEndpoint
{
    internal static async Task<IResult> CancelAsync(string projectId, string runId, HttpContext context,
        CurrentPlatformUser currentUser, IAuthorizationService authorization, IAntiforgery antiforgery,
        CancelDetectionRun cancel, CancellationToken token)
    {
        var access = await ProjectVersionAccess.ResolveAsync(projectId, context, currentUser, authorization,
            antiforgery, token, allowArchived: true);
        if (access.Error is not null)
            return access.Error;
        if (!ProjectEndpoints.TryParseId(runId, out var id))
            return Missing();
        if (context.Request.ContentLength > 0 || await context.Request.Body.ReadAsync(new byte[1], token) != 0)
            return Problem(400, "invalid_request", "Cancellation requires an empty body.");

        var result = await cancel.ExecuteAsync(access.Owner!, access.Id, id, token);
        return result.Status switch
        {
            CancellationStatus.Cancelled => Results.Ok(result.Run),
            CancellationStatus.Missing => Missing(),
            CancellationStatus.Unavailable => Problem(409, "cancellation_unavailable", "Running cancellation is unavailable."),
            _ => Problem(409, "run_state_conflict", "The current run state does not allow cancellation.")
        };
    }

    private static IResult Missing() => Problem(404, "run_not_found", "Detection run not found.");
}
