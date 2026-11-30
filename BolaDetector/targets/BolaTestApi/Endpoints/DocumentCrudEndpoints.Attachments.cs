using BolaTestApi.Documents;

namespace BolaTestApi.Endpoints;

internal static partial class DocumentCrudEndpoints
{
    private static void MapAttachmentRoutes(RouteGroupBuilder routes)
    {
        routes.MapPost("/{parentId}/attachments", (string parentId, AttachmentInput? input, HttpRequest request, TestDocumentStore store) =>
        {
            if (input?.Value is not { } value || !request.Headers.TryGetValue(CreationKeyHeader, out var keys) ||
                keys.Count != 1 || !Guid.TryParseExact(keys[0], "N", out var key) || key == Guid.Empty)
                return Results.BadRequest();

            var (outcome, creation, deleted) = store.CreateAttachment(parentId, Owner(request), key, value);
            if (creation is null) return MutationResponse(outcome);
            if (deleted) return Results.StatusCode(410);
            return Results.Created($"/documents/attachments/{creation.Attachment.Id:N}", creation);
        });
        routes.MapGet("/attachments/creations/{key:guid}", (Guid key, HttpRequest request, TestDocumentStore store) =>
        {
            var (creation, deleted) = store.RecoverAttachment(Owner(request), key);
            return creation is null ? Results.NoContent() : Results.Json(creation, statusCode: deleted ? 410 : 200);
        });
        routes.MapGet("/attachments/{id:guid}", (Guid id, HttpRequest request, TestDocumentStore store) =>
        {
            var (outcome, attachment) = store.FindAttachment(id, Owner(request));
            return attachment is null ? MutationResponse(outcome) : Results.Ok(attachment);
        });
        routes.MapPut("/attachments/{id:guid}", (Guid id, AttachmentInput? input, HttpRequest request, TestDocumentStore store) =>
            input?.Value is { } value ? MutationResponse(store.UpdateAttachment(id, Owner(request), value)) : Results.BadRequest());
        routes.MapDelete("/attachments/{id:guid}", (Guid id, HttpRequest request, TestDocumentStore store) =>
            MutationResponse(store.DeleteAttachment(id, Owner(request))));
    }

    private sealed record AttachmentInput(int? Value);
}
