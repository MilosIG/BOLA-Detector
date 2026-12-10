namespace BolaDetector.Application;

public sealed class ReadManagedProjects(IManagedProjectReader projects)
{
    public async Task<ManagedProjectPage> ExecuteAsync(string trustedOwnerId, ProjectPageQuery query, CancellationToken cancellationToken)
    {
        if (!PlatformUserId.IsValid(trustedOwnerId))
        {
            throw new ArgumentException("A valid trusted platform user ID is required.", nameof(trustedOwnerId));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var rows = await projects.ReadPageAsync(trustedOwnerId, query, cancellationToken);
        var items = rows.Take(query.Limit).ToArray();
        return new(items, rows.Count > query.Limit ? new(items[^1].CreatedAt, items[^1].Id) : null);
    }
}

public sealed record ManagedProjectPage(IReadOnlyList<ProjectDetails> Items, ProjectPageBoundary? Next);
