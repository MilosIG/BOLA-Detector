namespace BolaDetector.Application;

public interface IDetectionRunSubmissionStore
{
    Task<DetectionRunSubmissionResult> SubmitAsync(string trustedOwnerId, Guid projectId, uint configurationVersion,
        Guid runId, DateTime createdAt, CancellationToken token);
}

public enum DetectionRunSubmissionStatus { Created, ProjectMissing, ProjectArchived, ConfigurationMissing }

public sealed record SubmittedDetectionRun(Guid ProjectId, Guid RunId, string Kind, string Status, uint ConfigurationVersion,
    uint AuthorizationModelVersion, uint? OpenApiSpecificationVersion, DateTime CreatedAt, DateTime? StartedAt, DateTime? FinishedAt);

public sealed record DetectionRunSubmissionResult(DetectionRunSubmissionStatus Status, SubmittedDetectionRun? Run = null);
