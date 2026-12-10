using System.Globalization;
using BolaDetector.Api.Authentication;
using BolaDetector.Api.Authorization;
using BolaDetector.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Net.Http.Headers;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Endpoints;

internal static class OpenApiSpecificationEndpoints
{
    private const string VersionRoute = "OpenApiSpecificationVersion";

    internal static void MapOpenApiSpecs(this RouteGroupBuilder projects)
    {
        var specifications = projects.MapGroup("/{projectId}/openapi-specifications");
        specifications.MapPost("", UploadAsync);
        specifications.MapGet("", ListAsync);
        specifications.MapGet("/{version}", DetailsAsync).WithName(VersionRoute);
        specifications.MapGet("/{version}/content", ContentAsync);
    }

    private static async Task<IResult> UploadAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, IAntiforgery antiforgery, ManageOpenApiSpecifications specifications, LinkGenerator links,
        CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, antiforgery, token);
        if (access.Error is not null)
        {
            return access.Error;
        }

        var request = context.Request;
        if (request.ContentLength > ManageOpenApiSpecifications.MaximumBytes)
        {
            return BodyTooLarge();
        }

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) ||
            (mediaType.Charset.HasValue && !mediaType.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
        {
            return UnsupportedMediaType();
        }

        var format = mediaType.MediaType.Value?.ToLowerInvariant() switch
        {
            "application/json" => OpenApiDocumentFormat.Json,
            "application/yaml" => OpenApiDocumentFormat.Yaml,
            _ => (OpenApiDocumentFormat?)null
        };
        if (format is null)
        {
            return UnsupportedMediaType();
        }

        var capacity = (int)(request.ContentLength ?? ManageOpenApiSpecifications.MaximumBytes);
        var bytes = new byte[capacity + 1];
        var length = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, token);
        if (length > capacity)
        {
            return BodyTooLarge();
        }

        var result = await specifications.UploadAsync(access.Owner!, access.Id, format.Value, bytes.AsMemory(0, length), token);
        return result.Status switch
        {
            SpecificationUploadStatus.Created when result.Version is { } created => Results.Created(
                links.GetPathByName(context, VersionRoute, new { projectId = created.ProjectId, version = created.Version })
                    ?? throw new InvalidOperationException("The specification route is unavailable."), ToResponse(created)),
            SpecificationUploadStatus.Existing when result.Version is { } existing => Results.Ok(ToResponse(existing)),
            SpecificationUploadStatus.Missing => ProjectEndpoints.NotFound(),
            SpecificationUploadStatus.Archived => Archived(),
            SpecificationUploadStatus.Conflict => Problem(409, "version_conflict", "The existing version does not match the uploaded document."),
            SpecificationUploadStatus.Exhausted => Problem(409, "version_limit_reached", "No further specification versions can be created."),
            SpecificationUploadStatus.Invalid => Results.Problem(statusCode: 422, title: "The OpenAPI document was rejected.",
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "invalid_document",
                    ["errors"] = result.Diagnostics?.Select(diagnostic => new { diagnostic.Code }).ToArray()
                }),
            _ => throw new InvalidOperationException("The specification upload did not return a valid result.")
        };
    }

    private static async Task<IResult> ListAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, ManageOpenApiSpecifications specifications, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, null, token);
        if (access.Error is not null)
        {
            return access.Error;
        }

        var query = context.Request.Query;
        var limit = ProjectPageQuery.DefaultLimit;
        uint? beforeVersion = null;
        if (query.Any(entry => entry.Value.Count != 1 ||
            (!string.Equals(entry.Key, "limit", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(entry.Key, "beforeVersion", StringComparison.OrdinalIgnoreCase))) ||
            (query.TryGetValue("limit", out var size) &&
             (!int.TryParse(size[0], NumberStyles.None, CultureInfo.InvariantCulture, out limit) ||
              limit is < 1 or > ProjectPageQuery.MaximumLimit)))
        {
            return InvalidQuery();
        }

        if (query.TryGetValue("beforeVersion", out var before))
        {
            if (!TryVersion(before[0], out var boundary))
            {
                return InvalidQuery();
            }

            beforeVersion = boundary;
        }

        var page = await specifications.ListAsync(access.Owner!, access.Id, beforeVersion, limit, token);
        return Results.Ok(new SpecificationPageResponse(page.Items.Select(ToResponse).ToArray(), page.NextBeforeVersion));
    }

    private static async Task<IResult> DetailsAsync(string projectId, string version, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, IOpenApiSpecificationStore store, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, null, token);
        if (access.Error is not null)
        {
            return access.Error;
        }

        return TryVersion(version, out var number) &&
            await store.ReadVersionAsync(access.Owner!, access.Id, number, token) is { } row
            ? Results.Ok(ToResponse(row))
            : VersionNotFound();
    }

    private static async Task<IResult> ContentAsync(string projectId, string version, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, IOpenApiSpecificationStore store, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, null, token);
        if (access.Error is not null)
        {
            return access.Error;
        }

        if (!TryVersion(version, out var number) ||
            await store.ReadContentAsync(access.Owner!, access.Id, number, token) is not { } content)
        {
            return VersionNotFound();
        }

        context.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(content.Bytes, content.Format == "json" ? "application/json" : "application/yaml",
            $"openapi-{number.ToString(CultureInfo.InvariantCulture)}.{content.Format}");
    }

    private static async Task<(Guid Id, string? Owner, IResult? Error)> ResolveAsync(string projectId, HttpContext context,
        CurrentPlatformUser currentUser, IAuthorizationService authorization, IAntiforgery? antiforgery, CancellationToken token)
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
            ? (default, null, Archived())
            : (id, owner, null);
    }

    private static bool TryVersion(string? value, out uint version) =>
        uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version != 0;

    private static SpecificationVersionResponse ToResponse(SpecificationVersion row) =>
        new(row.ProjectId, row.Version, row.CreatedAt, row.ContentSha256, row.Format, row.ContentLength);

    private static IResult Archived() => Problem(409, "project_archived", "Archived projects cannot accept specification uploads.");
    private static IResult InvalidQuery() => Problem(400, "invalid_request", "Provide valid specification listing parameters.");
    private static IResult VersionNotFound() => Problem(404, "version_not_found", "Specification version not found.");
    private static IResult BodyTooLarge() => Problem(413, "body_too_large", "The specification exceeds the 1 MiB limit.");
    private static IResult UnsupportedMediaType() => Problem(415, "unsupported_media_type", "Use UTF-8 application/json or application/yaml.");

    private sealed record SpecificationVersionResponse(Guid ProjectId, uint Version, DateTime CreatedAt, string ContentSha256,
        string Format, int ContentLength);
    private sealed record SpecificationPageResponse(IReadOnlyList<SpecificationVersionResponse> Items, uint? NextBeforeVersion);
}
