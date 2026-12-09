using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

/// <summary>Stores a prepared, redacted historical graph. The caller admits evidence and establishes provenance before calling.</summary>
public interface IPreparedReportPersistence
{
    Task<ReportReceipt> AppendAsync(string trustedOwnerId, Guid projectId, PreparedHistoricalReport report, CancellationToken cancellationToken);
}

public enum ReportReceiptStatus { Created, Existing, Conflict }

public sealed record ReportReceipt(ReportReceiptStatus Status, Guid? RunId, Guid? ReportId);

public sealed record PreparedHistoricalReport(
    string IngestionKey, ImmutableArray<byte> RequestDigest, Guid RunId, Guid ReportId,
    uint? ConfigurationVersion, string RunKind, string RunStatus, string ReportJson, DateTime CreatedAt,
    ImmutableArray<PreparedExecution> Executions, ImmutableArray<PreparedFinding> Findings,
    ImmutableArray<PreparedLifecycle> Lifecycles, ImmutableArray<PreparedAssessment> Assessments,
    ImmutableArray<RecordedEvidenceArtifact> Artifacts, ImmutableArray<PreparedReplayResult> ReplayResults,
    DateTime? StartedAt = null, DateTime? FinishedAt = null, string? SourceReportId = null);

public sealed record PreparedExecution(
    Guid Id, string Source, string? Status = null, string? Operation = null,
    Guid? ScenarioId = null, string? ResourceType = null, string? ResourceId = null, DateTime? StartedAt = null);

public sealed record PreparedFinding(Guid Id, Guid ExecutionId, FindingVerdict Verdict, DateTime RecordedAt);

public sealed record PreparedLifecycle(Guid Id, ushort SchemaVersion, bool? UnresolvedCleanup, string HistoryJson);

public sealed record PreparedAssessment(
    string Kind, uint Number, string EvidenceStatus, Guid? ExecutionId = null, Guid? FindingId = null,
    Guid? LifecycleId = null, FindingVerdict? Verdict = null, bool? ExpectedAllowed = null,
    string? EvidenceJson = null, string? SourceAssessmentId = null, string? Source = null, string? Operation = null);

public sealed record PreparedReplayResult(
    uint Number, ReplayComparisonOutcome Outcome, string DetailsJson, string? ArtifactId = null,
    string? OriginalEntryKind = null, uint? OriginalEntryNumber = null,
    FindingVerdict? OriginalVerdict = null, FindingVerdict? CalculatedVerdict = null);
