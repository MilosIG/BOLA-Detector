namespace BolaDetector.Infrastructure.Persistence;

internal sealed class ScenarioExecutionEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public byte[] RunId { get; set; } = null!;
    public byte[] ExecutionId { get; set; } = null!;
    public byte[]? ScenarioId { get; set; }
    public string ExecutionSource { get; set; } = null!;
    public string? ExecutionStatus { get; set; }
    public string? Operation { get; set; }
    public string? ResourceType { get; set; }
    public string? ResourceId { get; set; }
    public DateTime? StartedAt { get; set; }
    public DetectionRunEntity DetectionRun { get; set; } = null!;
    public ICollection<FindingEntity> Findings { get; set; } = [];
    public ICollection<ReportAssessmentEntity> ReportAssessments { get; set; } = [];
}
