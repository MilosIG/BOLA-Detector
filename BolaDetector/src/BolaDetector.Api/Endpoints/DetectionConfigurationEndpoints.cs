using System.Text.Json;
using BolaDetector.Api.Authentication;
using BolaDetector.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using static BolaDetector.Api.Authentication.AuthenticationHttp;
using static BolaDetector.Api.Endpoints.ProjectVersionAccess;

namespace BolaDetector.Api.Endpoints;

internal static class DetectionConfigurationEndpoints
{
    private const string DetailsRoute = "DetectionConfigurationVersion";

    internal static void MapDetectionConfigurations(this RouteGroupBuilder projects)
    {
        var group = projects.MapGroup("/{projectId}/detection-configurations");
        group.MapPost("", CreateAsync);
        group.MapPost("/validate", ValidateAsync);
        group.MapGet("", ListAsync);
        group.MapGet("/{version}", DetailsAsync).WithName(DetailsRoute);
    }

    private static async Task<IResult> CreateAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, IAntiforgery antiforgery, ManageDetectionConfigurations configurations, LinkGenerator links, CancellationToken token)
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

        var result = await configurations.SubmitAsync(access.Owner!, access.Id, input!, true, token);
        return result.Status switch
        {
            ConfigurationWriteStatus.Created when result.Version is { } version => Results.Created(
                links.GetPathByName(context, DetailsRoute, new { projectId = access.Id, version = version.Version })
                    ?? throw new InvalidOperationException("The configuration route is unavailable."), version),
            ConfigurationWriteStatus.Existing when result.Version is { } version => Results.Ok(version),
            ConfigurationWriteStatus.Missing => ProjectEndpoints.NotFound(),
            ConfigurationWriteStatus.Archived => Archived(),
            ConfigurationWriteStatus.Conflict => Conflict(),
            ConfigurationWriteStatus.Exhausted => Problem(409, "version_limit_reached", "No further detection configuration versions can be created."),
            ConfigurationWriteStatus.DependencyMissing => MissingDependency(),
            ConfigurationWriteStatus.Invalid => Rejected(result.Errors!),
            _ => throw new InvalidOperationException("The configuration write did not return a valid result.")
        };
    }

    private static async Task<IResult> ValidateAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, IAntiforgery antiforgery, ManageDetectionConfigurations configurations, CancellationToken token)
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

        var result = await configurations.SubmitAsync(access.Owner!, access.Id, input!, false, token);
        return result.Status switch
        {
            ConfigurationWriteStatus.Valid => Results.Ok(new { valid = true }),
            ConfigurationWriteStatus.DependencyMissing => MissingDependency(),
            _ => Rejected(result.Errors!)
        };
    }

    private static async Task<IResult> ListAsync(string projectId, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, ManageDetectionConfigurations configurations, CancellationToken token)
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

        return Results.Ok(await configurations.ListAsync(access.Owner!, access.Id, before, limit, token));
    }

    private static async Task<IResult> DetailsAsync(string projectId, string version, HttpContext context, CurrentPlatformUser currentUser,
        IAuthorizationService authorization, IDetectionConfigurationStore store, ManageDetectionConfigurations configurations, CancellationToken token)
    {
        var access = await ResolveAsync(projectId, context, currentUser, authorization, null, token);
        if (access.Error is not null)
        {
            return access.Error;
        }

        if (!TryVersion(version, out var number) || await store.ReadAsync(access.Owner!, access.Id, number, token) is not { } row)
        {
            return Problem(404, "version_not_found", "Detection configuration version not found.");
        }

        var metadata = row.Version;
        var check = await configurations.SubmitAsync(access.Owner!, access.Id,
            new(metadata.SchemaVersion, metadata.AuthorizationModelVersion, metadata.OpenApiSpecificationVersion, row.Json), false, token);
        if (check.Status != ConfigurationWriteStatus.Valid)
            return Conflict();

        using var document = JsonDocument.Parse(row.Json);
        return Results.Ok(new
        {
            metadata.ProjectId,
            metadata.Version,
            metadata.SchemaVersion,
            metadata.AuthorizationModelVersion,
            metadata.OpenApiSpecificationVersion,
            metadata.CreatedAt,
            metadata.ContentSha256,
            configuration = document.RootElement.Clone()
        });
    }

    private static Task<(ConfigurationInput? Input, IResult? Error)> ReadAsync(HttpRequest request, CancellationToken token) =>
        ProjectJsonAdmission.ReadAsync(request, ManageOpenApiSpecifications.MaximumBytes, ReadConfiguration, InvalidRequest, token);

    private static ConfigurationInput? ReadConfiguration(JsonElement root)
    {
        ushort? schema = null;
        uint? authorizationModel = null;
        uint? specification = null;
        var hasSpecification = false;
        string? json = null;
        foreach (var field in root.EnumerateObject())
        {
            if (field.NameEquals("schemaVersion") && schema is null &&
                field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetUInt16(out var version))
                schema = version;
            else if (field.NameEquals("authorizationModelVersion") && authorizationModel is null &&
                ReadPositiveVersion(field.Value, out var modelVersion))
                authorizationModel = modelVersion;
            else if (field.NameEquals("openApiSpecificationVersion") && !hasSpecification &&
                (field.Value.ValueKind == JsonValueKind.Null || ReadPositiveVersion(field.Value, out _)))
            {
                hasSpecification = true;
                specification = field.Value.ValueKind == JsonValueKind.Null ? null : field.Value.GetUInt32();
            }
            else if (field.NameEquals("configuration") && json is null && field.Value.ValueKind == JsonValueKind.Object)
                json = field.Value.GetRawText();
            else
                return null;
        }

        return schema is { } number && authorizationModel is { } model && hasSpecification && json is not null
            ? new(number, model, specification, json)
            : null;
    }

    private static bool ReadPositiveVersion(JsonElement value, out uint version)
    {
        version = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out version) && version != 0;
    }

    private static IResult MissingDependency() => Problem(422, "invalid_version_reference", "A referenced version is unavailable in this project.");

    private static IResult Rejected(IReadOnlyList<ConfigurationValidationError> errors) => Results.Problem(statusCode: 422,
        title: "The detection configuration was rejected.", extensions: new Dictionary<string, object?>
        {
            ["code"] = "invalid_document",
            ["errors"] = errors.Select(error => new { error.Code, error.Path }).ToArray()
        });

    private static IResult InvalidRequest() => Problem(400, "invalid_request", "Provide valid detection configuration input.");
    private static IResult Archived() => Problem(409, "project_archived", "Archived projects cannot accept configuration submissions.");
    private static IResult Conflict() => Problem(409, "version_conflict", "The stored detection configuration conflicts with the admitted version.");
}
