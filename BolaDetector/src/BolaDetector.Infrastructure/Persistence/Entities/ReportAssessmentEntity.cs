namespace BolaDetector.Infrastructure.Persistence;

internal sealed class ReportAssessmentEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public byte[] RunId { get; set; } = null!;
    public byte[] ReportId { get; set; } = null!;
    public string EntryKind { get; set; } = null!;
    public uint EntryNo { get; set; }
    public string? SourceAssessmentId { get; set; }
    public byte[]? ExecutionId { get; set; }
    public byte[]? FindingId { get; set; }
    public byte[]? LifecycleId { get; set; }
    public string? Source { get; set; }
    public string? Operation { get; set; }
    public string? Verdict { get; set; }
    public byte? ExpectedAllowed { get; set; }
    public string EvidenceStatus { get; set; } = null!;
    public string? Evidence { get; set; }
    public DetectionReportEntity DetectionReport { get; set; } = null!;
    public FindingEntity? Finding { get; set; }
    public ICollection<ReportReplayResultEntity> ReportReplayResults { get; set; } = [];
    public RunLifecycleEntity? RunLifecycle { get; set; }
    public ScenarioExecutionEntity? ScenarioExecution { get; set; }
}
