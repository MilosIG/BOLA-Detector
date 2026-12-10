namespace BolaDetector.Application;

public interface IManagedProjectReader
{
    // Returns at most limit + 1 rows in descending creation timestamp and UUID byte order.
    Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string trustedOwnerId, ProjectPageQuery query, CancellationToken cancellationToken);

    Task<ProjectDetails?> FindDetailsAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken);
}

public sealed record ProjectDetails(Guid Id, string Name, DateTime CreatedAt, DateTime? ArchivedAt);

public enum ProjectStateFilter { All, Active, Archived }

public sealed record ProjectPageBoundary(DateTime CreatedAt, Guid Id);

public sealed class ProjectPageQuery
{
    public const int DefaultLimit = 25;
    public const int MaximumLimit = 100;

    public ProjectPageQuery(ProjectStateFilter state = ProjectStateFilter.All, int limit = DefaultLimit, ProjectPageBoundary? after = null)
    {
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaximumLimit);
        if (after is not null && (after.Id == Guid.Empty || after.CreatedAt.Kind != DateTimeKind.Utc ||
            after.CreatedAt.Year < 1000 || after.CreatedAt.Ticks % TimeSpan.TicksPerMicrosecond != 0))
        {
            throw new ArgumentException("Invalid project page boundary.", nameof(after));
        }

        State = state;
        Limit = limit;
        After = after;
    }

    public ProjectStateFilter State { get; }
    public int Limit { get; }
    public ProjectPageBoundary? After { get; }
}
