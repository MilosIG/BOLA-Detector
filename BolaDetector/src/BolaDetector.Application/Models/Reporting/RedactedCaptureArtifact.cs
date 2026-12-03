using System.Collections.Immutable;

namespace BolaDetector.Application;

public sealed record CaptureProducer(string SourceId, string Producer, string ProducerVersion);
public sealed record PreparedCaptureComparison(bool BaselineVerified, bool ProtectedDataMatched,
    bool SemanticComparisonComplete, bool EmptyResponseObserved);

public sealed record RedactedReadObservation(Guid ExecutionId, string Method, string Route, string OperationKey,
    string Actor, string ResourceId, string Owner, Guid OrganizationId, Guid ActorOrganizationId,
    int? StatusCode, int BodyBytes, bool ResponseError, int? Order, DateTimeOffset? Timestamp);

public sealed record RedactedCapturePayload(int FormatVersion, int RedactionPolicyVersion, CaptureProducer Producer,
    Guid OriginalExecutionId, DateTimeOffset CreatedAt, string CaseId, string LogicalResource, AuthorizationEvidenceSource Source,
    ImmutableArray<RedactedReadObservation> Observations, PreparedCaptureComparison Comparison);

public sealed record RedactedCaptureArtifact(RedactedCapturePayload Payload, string Sha256);
