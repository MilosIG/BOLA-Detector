namespace BolaTestApi.Documents;

internal sealed record TestAttachment(Guid Id, string ParentId, string Owner, string Organization, int Value);
internal sealed record AttachmentCreation(Guid Key, TestAttachment Attachment);

public sealed partial class TestDocumentStore
{
    private readonly Dictionary<Guid, TestAttachment> attachments = [];
    private readonly Dictionary<(string Owner, string Organization, Guid Key), AttachmentCreation> attachmentCreations = [];

    internal (DocumentMutationResult Outcome, AttachmentCreation? Creation, bool Deleted) CreateAttachment(
        string parentId, string owner, Guid key, int value)
    {
        lock (gate)
        {
            var scope = (owner, Organization, key);
            if (attachmentCreations.TryGetValue(scope, out var existing))
            {
                var attachment = existing.Attachment;
                return attachment.ParentId != parentId || attachment.Value != value
                    ? (DocumentMutationResult.Conflict, null, false)
                    : (DocumentMutationResult.Applied, existing, !attachments.ContainsKey(attachment.Id));
            }

            if (!documents.TryGetValue(parentId, out var parent))
                return (DocumentMutationResult.NotFound, null, false);
            if (parent.Owner != owner || parent.Organization != Organization)
                return (DocumentMutationResult.Forbidden, null, false);

            Guid id;
            do
            {
                id = Guid.NewGuid();
            } while (AttachmentIdentityExists(id) || DocumentIdentityExists(id.ToString("N")));

            var created = new TestAttachment(id, parent.Id, owner, parent.Organization, value);
            var creation = new AttachmentCreation(key, created);
            attachments.Add(id, created);
            attachmentCreations.Add(scope, creation);
            return (DocumentMutationResult.Applied, creation, false);
        }
    }

    private bool AttachmentIdentityExists(Guid id) =>
        attachments.ContainsKey(id) || attachmentCreations.Values.Any(item => item.Attachment.Id == id);

    internal (AttachmentCreation? Creation, bool Deleted) RecoverAttachment(string owner, Guid key)
    {
        lock (gate)
        {
            var creation = attachmentCreations.GetValueOrDefault((owner, Organization, key));
            return (creation, creation is not null && !attachments.ContainsKey(creation.Attachment.Id));
        }
    }

    internal (DocumentMutationResult Outcome, TestAttachment? Attachment) FindAttachment(Guid id, string owner)
    {
        lock (gate)
            return FindAttachmentUnderLock(id, owner);
    }

    private (DocumentMutationResult Outcome, TestAttachment? Attachment) FindAttachmentUnderLock(Guid id, string owner)
    {
        if (!attachments.TryGetValue(id, out var attachment))
            return (DocumentMutationResult.NotFound, null);
        return attachment.Owner == owner && attachment.Organization == Organization
            ? (DocumentMutationResult.Applied, attachment)
            : (DocumentMutationResult.Forbidden, null);
    }

    internal DocumentMutationResult UpdateAttachment(Guid id, string owner, int value)
    {
        lock (gate)
        {
            var (outcome, attachment) = FindAttachmentUnderLock(id, owner);
            if (attachment is not null)
                attachments[id] = attachment with { Value = value };
            return outcome;
        }
    }

    internal DocumentMutationResult DeleteAttachment(Guid id, string owner)
    {
        lock (gate)
        {
            var (outcome, attachment) = FindAttachmentUnderLock(id, owner);
            if (attachment is not null)
                attachments.Remove(id);
            return outcome;
        }
    }
}
