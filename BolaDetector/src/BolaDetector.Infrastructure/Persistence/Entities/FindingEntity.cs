namespace BolaDetector.Infrastructure.Persistence;

internal sealed class FindingEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public byte[] RunId { get; set; } = null!;
    public byte[] ExecutionId { get; set; } = null!;
    public byte[] FindingId { get; set; } = null!;
    public string OriginalVerdict { get; set; } = null!;
    public DateTime RecordedAt { get; set; }
    public ICollection<ReportAssessmentEntity> ReportAssessments { get; set; } = [];
    public ScenarioExecutionEntity ScenarioExecution { get; set; } = null!;
}
