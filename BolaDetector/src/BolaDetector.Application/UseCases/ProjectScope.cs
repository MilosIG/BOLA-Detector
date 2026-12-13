namespace BolaDetector.Application;

internal static class ProjectScope
{
    // This checks the caller contract. Ownership still has to be enforced by the store.
    internal static void Validate(string ownerId, Guid projectId, CancellationToken token)
    {
        if (!PlatformUserId.IsValid(ownerId) || projectId == Guid.Empty)
            throw new ArgumentException("A valid trusted owner and project ID are required.");

        token.ThrowIfCancellationRequested();
    }

    internal static void ValidateVersionPage(string ownerId, Guid projectId, uint? beforeVersion, int limit,
        CancellationToken token)
    {
        Validate(ownerId, projectId, token);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, ProjectPageQuery.MaximumLimit);
        if (beforeVersion == 0)
            throw new ArgumentOutOfRangeException(nameof(beforeVersion));
    }
}
