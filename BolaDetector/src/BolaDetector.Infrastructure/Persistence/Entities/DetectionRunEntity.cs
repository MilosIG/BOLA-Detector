namespace BolaDetector.Infrastructure.Persistence;

internal sealed class DetectionRunEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public byte[] RunId { get; set; } = null!;
    public uint? ConfigurationVersionNo { get; set; }
    public string RunKind { get; set; } = null!;
    public string Status { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public DetectionConfigurationVersionEntity? DetectionConfigurationVersion { get; set; }
    public ICollection<DetectionReportEntity> DetectionReports { get; set; } = [];
    public ProjectEntity Project { get; set; } = null!;
    public ICollection<RunLifecycleEntity> RunLifecycles { get; set; } = [];
    public ICollection<ScenarioExecutionEntity> ScenarioExecutions { get; set; } = [];
}
