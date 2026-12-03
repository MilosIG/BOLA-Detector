using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BolaDetector.Application;

namespace BolaDetector.Infrastructure;

public sealed class LocalHttpRelatedResourceSessions(HttpClient client, ITestCredentialProvider credentials)
    : IRelatedResourceSessionFactory, IOwnerRelatedResourceSessionFactory
{
    public LocalHttpRelatedResourceSessions(HttpClient client) : this(client, new EnvironmentTestCredentialProvider()) { }

    public IRelatedResourceSession Open() => new Session(client, "alice");

    public IRelatedResourceSession Open(ConfiguredIdentity owner, ValidatedDetectionConfiguration configuration)
    {
        if (!configuration.Identities.Contains(owner) || !LocalCrudOwnerProfile.Supports(owner) ||
            credentials.Resolve(owner.Identity) != owner.Name)
            throw new InvalidOperationException("The assigned local owner credential is unavailable or inconsistent.");

        return new Session(client, owner.Name);
    }

    internal static string DocumentTitle(int value) => value.ToString(CultureInfo.InvariantCulture);

    private sealed class Session(HttpClient client, string owner) : IRelatedResourceSession
    {
        private const string Documents = "/documents";
        private const string Attachments = "/documents/attachments";
        private static readonly Uri Origin = new(DetectionInputPolicy.LocalOrigin);
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        public string Owner => owner;
        public string Organization => LocalCrudOwnerProfile.Organization;

        public Task<RelatedCreation> CreateAsync(ResourceCreationIntent intent, CancellationToken cancellationToken) =>
            CorrelateAsync(intent, create: true, cancellationToken);

        public Task<RelatedCreation> RecoverAsync(ResourceCreationIntent intent, CancellationToken cancellationToken) =>
            CorrelateAsync(intent, create: false, cancellationToken);

        public Task<ResourceObservation> ObserveAsync(ResourceIdentity identity, CancellationToken cancellationToken) =>
            SendAsync(HttpMethod.Get, ResourcePath(identity), null, null,
                async (response, token) =>
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        return new ResourceObservation(ResourceAvailability.Absent);
                    var state = response.StatusCode == HttpStatusCode.OK
                        ? await ReadStateAsync(identity.Type, response.Content, token) : null;
                    return state is null ? new(ResourceAvailability.Unavailable) : new(ResourceAvailability.Present, state);
                }, new ResourceObservation(ResourceAvailability.Unavailable), cancellationToken);

        public Task<bool> UpdateAsync(ResourceIdentity identity, int value, CancellationToken cancellationToken) =>
            SendAsync(HttpMethod.Put, ResourcePath(identity), CreateBody(identity.Type, value), null,
                AcknowledgedAsync, false, cancellationToken);

        public Task<bool> DeleteAsync(ResourceIdentity identity, CancellationToken cancellationToken) =>
            SendAsync(HttpMethod.Delete, ResourcePath(identity), null, null, AcknowledgedAsync, false, cancellationToken);

        private async Task<RelatedCreation> CorrelateAsync(ResourceCreationIntent intent, bool create, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var createPath = intent switch
            {
                { Type: RelatedResourceType.Document, Parent: null } => Documents,
                { Type: RelatedResourceType.Attachment, Parent: { Type: RelatedResourceType.Document, Id: var parent } }
                    when parent != Guid.Empty => $"{Documents}/{parent:N}/attachments",
                _ => null
            };
            if (createPath is null || intent.Key == Guid.Empty)
                return new(RelatedCreationOutcome.Rejected);

            var path = create ? createPath : $"{Collection(intent.Type)}/creations/{intent.Key:N}";
            return await SendAsync(create ? HttpMethod.Post : HttpMethod.Get, path,
                create ? CreateBody(intent.Type, intent.Value) : null, create ? intent.Key : null,
                (response, deadline) => ReadCreationAsync(intent, create, response, deadline),
                new RelatedCreation(RelatedCreationOutcome.Unconfirmed), token);
        }

        private async Task<RelatedCreation> ReadCreationAsync(ResourceCreationIntent intent, bool create,
            HttpResponseMessage response, CancellationToken token)
        {
            if (create && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or
                HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.Gone)
                return new(RelatedCreationOutcome.Rejected);
            if (create ? response.StatusCode != HttpStatusCode.Created :
                response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Gone))
                return new(RelatedCreationOutcome.Unconfirmed);

            using var json = await BoundedJsonResponse.ReadAsync(response.Content, token);
            if (json is null)
                return new(RelatedCreationOutcome.Unconfirmed);

            Guid key;
            ResourceState? state;
            if (intent.Type == RelatedResourceType.Document)
            {
                var record = json.RootElement.Deserialize<DocumentCreationResponse>(JsonOptions);
                key = record?.Key ?? Guid.Empty;
                var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DocumentTitle(intent.Value))));
                state = record?.IntentDigest == digest
                    ? ToState(RelatedResourceType.Document, record.Id, record.Owner, record.Organization, null, intent.Value)
                    : null;
            }
            else
            {
                var record = json.RootElement.Deserialize<AttachmentCreationResponse>(JsonOptions);
                key = record?.Key ?? Guid.Empty;
                state = ToAttachmentState(record?.Attachment);
            }

            if (key != intent.Key || state is null || state.Owner != Owner || state.Organization != Organization ||
                state.Parent != intent.Parent || state.Value != intent.Value ||
                (create && response.Headers.Location?.OriginalString != ResourcePath(state.Identity)))
                return new(RelatedCreationOutcome.Unconfirmed);

            // The registry also checks uniqueness within the execution before binding the ID.
            return new(RelatedCreationOutcome.Confirmed, intent, state);
        }

        private static async Task<ResourceState?> ReadStateAsync(RelatedResourceType type, HttpContent content, CancellationToken token)
        {
            using var json = await BoundedJsonResponse.ReadAsync(content, token);
            if (json is null)
                return null;
            if (type == RelatedResourceType.Attachment)
                return ToAttachmentState(json.RootElement.Deserialize<AttachmentResponse>(JsonOptions));

            var document = json.RootElement.Deserialize<DocumentResponse>(JsonOptions);
            return int.TryParse(document?.Title, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
                ? ToState(type, document!.Id, document.Owner, document.Organization, null, value)
                : null;
        }

        private static ResourceState? ToAttachmentState(AttachmentResponse? attachment) =>
            attachment is { Value: { } value } && Guid.TryParseExact(attachment.ParentId, "N", out var parent) && parent != Guid.Empty
                ? ToState(RelatedResourceType.Attachment, attachment.Id, attachment.Owner, attachment.Organization,
                    new ResourceIdentity(parent, RelatedResourceType.Document), value)
                : null;

        private static ResourceState? ToState(RelatedResourceType type, string? id, string? owner, string? organization,
            ResourceIdentity? parent, int value) =>
            Guid.TryParse(id, out var parsed) && parsed != Guid.Empty &&
                !string.IsNullOrEmpty(owner) && !string.IsNullOrEmpty(organization)
                ? new ResourceState(new(parsed, type), owner, organization, parent, value)
                : null;

        private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, Guid? key,
            Func<HttpResponseMessage, CancellationToken, Task<T>> read, T unavailable, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(RequestTimeout);
            using var request = new HttpRequestMessage(method, new Uri(Origin, path));
            request.Headers.Add("X-Test-User", Owner);
            if (key is { } creationKey)
                request.Headers.Add("X-Creation-Key", creationKey.ToString("N"));
            if (body is not null)
                request.Content = JsonContent.Create(body);

            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                return await read(response, deadline.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return unavailable;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
            {
                return unavailable;
            }
        }

        private static Task<bool> AcknowledgedAsync(HttpResponseMessage response, CancellationToken token) =>
            Task.FromResult(response.StatusCode == HttpStatusCode.NoContent);

        private static object CreateBody(RelatedResourceType type, int value) =>
            type == RelatedResourceType.Document ? new { title = DocumentTitle(value) } : new { value };
        private static string Collection(RelatedResourceType type) => type switch
        {
            RelatedResourceType.Document => Documents,
            RelatedResourceType.Attachment => Attachments,
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        private static string ResourcePath(ResourceIdentity identity) => $"{Collection(identity.Type)}/{identity.Id:N}";

        private sealed record DocumentResponse(string? Id, string? Owner, string? Organization, string? Title);
        private sealed record DocumentCreationResponse(Guid Key, string? Id, string? Owner, string? Organization, string? IntentDigest);
        private sealed record AttachmentResponse(string? Id, string? ParentId, string? Owner, string? Organization, int? Value);
        private sealed record AttachmentCreationResponse(Guid Key, AttachmentResponse? Attachment);
    }
}
