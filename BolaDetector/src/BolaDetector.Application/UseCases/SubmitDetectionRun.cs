namespace BolaDetector.Application;

public sealed class SubmitDetectionRun(IDetectionRunSubmissionStore store, TimeProvider clock)
{
    public Task<DetectionRunSubmissionResult> ExecuteAsync(string trustedOwnerId, Guid projectId, uint configurationVersion,
        CancellationToken token)
    {
        if (!PlatformUserId.IsValid(trustedOwnerId))
            throw new ArgumentException("A valid trusted platform user ID is required.", nameof(trustedOwnerId));
        if (projectId == Guid.Empty)
            throw new ArgumentException("A project identifier is required.", nameof(projectId));
        ArgumentOutOfRangeException.ThrowIfZero(configurationVersion);
        token.ThrowIfCancellationRequested();

        var now = clock.GetUtcNow().UtcDateTime;
        var createdAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        return store.SubmitAsync(trustedOwnerId, projectId, configurationVersion, Guid.NewGuid(), createdAt, token);
    }
}
