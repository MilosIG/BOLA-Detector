using System.Text.Json;
using BolaDetector.Api.Authentication;
using BolaDetector.Application;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Net.Http.Headers;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Endpoints;

internal static class ProjectCreationEndpoint
{
    private const int BodyLimit = 4096;

    internal static async Task<IResult> CreateAsync(HttpContext context, CurrentPlatformUser currentUser,
        IAntiforgery antiforgery, CreateProject create, LinkGenerator links, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            return RequireHttps();
        }

        if (currentUser.ResolveId(context.User) is not { } ownerId)
        {
            return Results.Challenge(authenticationSchemes: [IdentityConstants.ApplicationScheme]);
        }

        if (!await HasAntiforgeryAsync(context, antiforgery))
        {
            return InvalidAntiforgery();
        }

        var request = context.Request;
        if (request.ContentLength > BodyLimit)
        {
            return BodyTooLarge();
        }

        if (request.ContentLength == 0 || context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == false)
        {
            return InvalidRequest();
        }

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) ||
            !mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
            (mediaType.Charset.HasValue && !mediaType.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
        {
            return Problem(415, "unsupported_media_type", "Use application/json with UTF-8 encoding.");
        }

        var buffer = new byte[BodyLimit + 1];
        var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken);
        if (length > BodyLimit)
        {
            return BodyTooLarge();
        }

        if (Parse(buffer.AsMemory(0, length)) is not { } input)
        {
            return InvalidRequest();
        }

        try
        {
            var project = await create.ExecuteAsync(ownerId, input.Name, cancellationToken);
            if (project is null)
            {
                return InvalidRequest();
            }

            var location = links.GetPathByName(context, ProjectEndpoints.DetailsRoute, new { projectId = project.Id })
                ?? throw new InvalidOperationException("The project details route is unavailable.");
            return Results.Created(location, new ProjectDetailsResponse(project.Id, project.Name, project.CreatedAt, null));
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Challenge(authenticationSchemes: [IdentityConstants.ApplicationScheme]);
        }
    }

    private static ProjectCreationRequest? Parse(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var json = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var fields = json.RootElement.EnumerateObject();
            if (!fields.MoveNext() || !fields.Current.NameEquals("name") ||
                fields.Current.Value.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var input = new ProjectCreationRequest(fields.Current.Value.GetString());
            return fields.MoveNext() ? null : input;
        }
        catch (Exception failure) when (failure is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static IResult InvalidRequest() => Problem(400, "invalid_request", "Provide a valid project name.");
    private static IResult BodyTooLarge() => Problem(413, "body_too_large", "Project requests are limited to 4 KiB.");

    private sealed record ProjectCreationRequest(string? Name);
}
