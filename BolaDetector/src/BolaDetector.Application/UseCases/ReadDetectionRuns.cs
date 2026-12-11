namespace BolaDetector.Application;

public interface IDetectionRunReader
{
    Task<IReadOnlyList<SubmittedDetectionRun>> ListAsync(string owner, Guid project, DetectionRunQuery query, CancellationToken token);
    Task<SubmittedDetectionRun?> FindAsync(string owner, Guid project, Guid run, CancellationToken token);
}

public sealed record DetectionRunBoundary(DateTime CreatedAt, Guid RunId);
public sealed record DetectionRunPage(IReadOnlyList<SubmittedDetectionRun> Items, DetectionRunBoundary? Next);

public sealed class DetectionRunQuery
{
    public DetectionRunQuery(int limit, string? status = null, uint? configurationVersion = null, DetectionRunBoundary? after = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, ProjectPageQuery.MaximumLimit);
        if (status is not null && StatusCode(status) == 0)
            throw new ArgumentException("Unsupported managed run status.", nameof(status));
        if (configurationVersion == 0)
            throw new ArgumentOutOfRangeException(nameof(configurationVersion));
        if (after is not null && (after.RunId == Guid.Empty || after.CreatedAt.Kind != DateTimeKind.Utc ||
            after.CreatedAt.Year < 1000 || after.CreatedAt.Ticks % TimeSpan.TicksPerMicrosecond != 0))
            throw new ArgumentException("Invalid run boundary.", nameof(after));

        Limit = limit;
        Status = status;
        ConfigurationVersion = configurationVersion;
        After = after;
    }

    public int Limit { get; }
    public string? Status { get; }
    public uint? ConfigurationVersion { get; }
    public DetectionRunBoundary? After { get; }

    public static byte StatusCode(string? status) => status switch
    {
        "submitted" => 1,
        "running" => 2,
        "completed" => 3,
        "incomplete" => 4,
        "failed" => 5,
        "cancelled" => 6,
        _ => 0
    };
}

public sealed class ReadDetectionRuns(IDetectionRunReader reader)
{
    public async Task<DetectionRunPage> ListAsync(string owner, Guid project, DetectionRunQuery query, CancellationToken token)
    {
        ValidateScope(owner, project, token);
        var rows = await reader.ListAsync(owner, project, query, token);
        var items = rows.Take(query.Limit).ToArray();
        return new(items, rows.Count > query.Limit ? new(items[^1].CreatedAt, items[^1].RunId) : null);
    }

    public Task<SubmittedDetectionRun?> DetailsAsync(string owner, Guid project, Guid run, CancellationToken token)
    {
        ValidateScope(owner, project, token);
        if (run == Guid.Empty)
            throw new ArgumentException("A run identifier is required.", nameof(run));
        return reader.FindAsync(owner, project, run, token);
    }

    private static void ValidateScope(string owner, Guid project, CancellationToken token)
    {
        if (!PlatformUserId.IsValid(owner) || project == Guid.Empty)
            throw new ArgumentException("A trusted owner and project identifier are required.");
        token.ThrowIfCancellationRequested();
    }
}
