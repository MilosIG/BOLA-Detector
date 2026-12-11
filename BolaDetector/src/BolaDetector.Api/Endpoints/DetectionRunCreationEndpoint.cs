using System.Text.Json;
using BolaDetector.Api.Authentication;
using BolaDetector.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using static BolaDetector.Api.Authentication.AuthenticationHttp;
using static BolaDetector.Api.Endpoints.ProjectVersionAccess;

namespace BolaDetector.Api.Endpoints;

internal static class DetectionRunCreationEndpoint
{
    internal static async Task<IResult> CreateAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, IAntiforgery antiforgery, SubmitDetectionRun submit, LinkGenerator links, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, antiforgery, token, Archived());
        if (access.Error is not null)
            return access.Error;

        if (context.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false })
            return InvalidRequest();

        var (input, error) = await ProjectJsonAdmission.ReadAsync(context.Request, 4 * 1024, ReadSubmission,
            InvalidRequest, token, "The request exceeds the 4 KiB limit.");
        if (error is not null)
            return error;

        var result = await submit.ExecuteAsync(access.Owner!, access.Id, input!.ConfigurationVersion, token);
        return result.Status switch
        {
            DetectionRunSubmissionStatus.Created when result.Run is { } run =>
                Results.Created(links.GetPathByName(context, DetectionRunReadEndpoints.DetailsRoute,
                    new { projectId = run.ProjectId, runId = run.RunId })
                    ?? throw new InvalidOperationException("The run details route is unavailable."), run),
            DetectionRunSubmissionStatus.ProjectMissing => ProjectEndpoints.NotFound(),
            DetectionRunSubmissionStatus.ProjectArchived => Archived(),
            DetectionRunSubmissionStatus.ConfigurationMissing =>
                Problem(422, "invalid_version_reference", "A referenced version is unavailable in this project."),
            _ => throw new InvalidOperationException("Submission did not return a valid result.")
        };
    }

    private static Submission? ReadSubmission(JsonElement root)
    {
        var fields = root.EnumerateObject();
        if (!fields.MoveNext() || !fields.Current.NameEquals("configurationVersion") ||
            fields.Current.Value.ValueKind != JsonValueKind.Number ||
            !fields.Current.Value.TryGetUInt32(out var version) || version == 0 || fields.MoveNext())
            return null;

        return new(version);
    }

    private static IResult Archived() => Problem(409, "project_archived", "Archived projects cannot accept run submissions.");

    private static IResult InvalidRequest() => Problem(400, "invalid_request", "Provide one positive configuration version.");

    private sealed record Submission(uint ConfigurationVersion);
}
