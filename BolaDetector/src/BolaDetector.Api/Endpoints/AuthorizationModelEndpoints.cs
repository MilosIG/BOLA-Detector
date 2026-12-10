using System.Text;
using System.Text.Json;
using BolaDetector.Api.Authentication;
using BolaDetector.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Net.Http.Headers;
using static BolaDetector.Api.Authentication.AuthenticationHttp;
using static BolaDetector.Api.Endpoints.ProjectVersionAccess;

namespace BolaDetector.Api.Endpoints;

internal static class AuthorizationModelEndpoints
{
    private const string DetailsRoute = "AuthorizationModelVersion";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static void MapAuthorizationModels(this RouteGroupBuilder projects)
    {
        var group = projects.MapGroup("/{projectId}/authorization-models");
        group.MapPost("", CreateAsync);
        group.MapPost("/validate", ValidateAsync);
        group.MapGet("", ListAsync);
        group.MapGet("/{version}", DetailsAsync).WithName(DetailsRoute);
    }

    private static async Task<IResult> CreateAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, IAntiforgery antiforgery, ManageAuthorizationModels models, LinkGenerator links, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, antiforgery, token, Archived());
        if (access.Error is not null)
        {
            return access.Error;
        }

        var (input, error) = await ReadAsync(context.Request, token);
        if (error is not null)
        {
            return error;
        }

        var result = await models.CreateAsync(access.Owner!, access.Id, input!.SchemaVersion, input.Json, token);
        return result.Status switch
        {
            ModelWriteStatus.Created when result.Version is { } version => Results.Created(
                links.GetPathByName(context, DetailsRoute, new { projectId = access.Id, version = version.Version })
                    ?? throw new InvalidOperationException("The model route is unavailable."), version),
            ModelWriteStatus.Existing when result.Version is { } version => Results.Ok(version),
            ModelWriteStatus.Missing => ProjectEndpoints.NotFound(),
            ModelWriteStatus.Archived => Archived(),
            ModelWriteStatus.Conflict => Conflict(),
            ModelWriteStatus.Exhausted => Problem(409, "version_limit_reached", "No further authorization model versions can be created."),
            ModelWriteStatus.Invalid => Rejected(result.Errors!),
            _ => throw new InvalidOperationException("The model write did not return a valid result.")
        };
    }

    private static async Task<IResult> ValidateAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, IAntiforgery antiforgery, ManageAuthorizationModels models, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, antiforgery, token, Archived());
        if (access.Error is not null)
        {
            return access.Error;
        }

        var (input, error) = await ReadAsync(context.Request, token);
        if (error is not null)
        {
            return error;
        }

        var errors = models.Validate(input!.SchemaVersion, input.Json, token);
        return errors.Count == 0 ? Results.Ok(new { valid = true }) : Rejected(errors);
    }

    private static async Task<IResult> ListAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, ManageAuthorizationModels models, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, null, token);
        if (access.Error is not null)
        {
            return access.Error;
        }

        if (!TryReadPage(context.Request.Query, out var limit, out var before))
        {
            return InvalidRequest();
        }

        return Results.Ok(await models.ListAsync(access.Owner!, access.Id, before, limit, token));
    }

    private static async Task<IResult> DetailsAsync(string projectId, string version, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, IAuthorizationModelStore store, ManageAuthorizationModels models, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, null, token);
        if (access.Error is not null)
        {
            return access.Error;
        }

        if (!TryVersion(version, out var number) || await store.ReadAsync(access.Owner!, access.Id, number, token) is not { } row)
        {
            return Problem(404, "version_not_found", "Authorization model version not found.");
        }

        if (models.Validate(row.Version.SchemaVersion, row.Json, token).Count != 0)
        {
            return Conflict();
        }

        using var model = JsonDocument.Parse(row.Json);
        return Results.Ok(new ModelDetails(row.Version.ProjectId, row.Version.Version, row.Version.SchemaVersion,
            row.Version.CreatedAt, row.Version.ContentSha256, model.RootElement.Clone()));
    }

    private static async Task<(ModelInput? Input, IResult? Error)> ReadAsync(HttpRequest request, CancellationToken token)
    {
        if (request.ContentLength > ManageAuthorizationModels.MaximumBytes)
        {
            return (null, TooLarge());
        }

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) ||
            !mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
            (mediaType.Charset.HasValue && !mediaType.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
        {
            return (null, request.ContentLength == 0 ? InvalidRequest() :
                Problem(415, "unsupported_media_type", "Use UTF-8 application/json."));
        }

        var capacity = (int)(request.ContentLength ?? ManageAuthorizationModels.MaximumBytes);
        var bytes = new byte[capacity + 1];
        var length = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, token);
        if (length > capacity)
        {
            return (null, TooLarge());
        }

        try
        {
            using var document = JsonDocument.Parse(Utf8.GetString(bytes, 0, length), new JsonDocumentOptions { MaxDepth = 33 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, InvalidRequest());
            }

            ushort? schema = null;
            string? json = null;
            foreach (var field in document.RootElement.EnumerateObject())
            {
                if (field.NameEquals("schemaVersion") && schema is null &&
                    field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetUInt16(out var value))
                {
                    schema = value;
                }
                else if (field.NameEquals("model") && json is null && field.Value.ValueKind == JsonValueKind.Object)
                {
                    json = field.Value.GetRawText();
                }
                else
                {
                    return (null, InvalidRequest());
                }
            }

            return schema is { } version && json is not null ? (new(version, json), null) : (null, InvalidRequest());
        }
        catch (Exception failure) when (failure is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            return (null, InvalidRequest());
        }
    }

    private static IResult Rejected(IReadOnlyList<ConfigurationValidationError> errors) => Results.Problem(statusCode: 422,
        title: "The authorization model was rejected.", extensions: new Dictionary<string, object?>
        {
            ["code"] = "invalid_document",
            ["errors"] = errors.Select(error => new { error.Code, error.Path }).ToArray()
        });

    private static IResult InvalidRequest() => Problem(400, "invalid_request", "Provide valid authorization model input.");
    private static IResult TooLarge() => Problem(413, "body_too_large", "The request exceeds the 1 MiB limit.");
    private static IResult Archived() => Problem(409, "project_archived", "Archived projects cannot accept model submissions.");
    private static IResult Conflict() => Problem(409, "version_conflict", "The stored authorization model cannot be returned as an admitted version.");

    private sealed record ModelInput(ushort SchemaVersion, string Json);
    private sealed record ModelDetails(Guid ProjectId, uint Version, ushort SchemaVersion, DateTime CreatedAt,
        string ContentSha256, JsonElement Model);
}
