namespace BolaDetector.Infrastructure.Persistence;

internal sealed class RunLifecycleEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public byte[] RunId { get; set; } = null!;
    public byte[] LifecycleId { get; set; } = null!;
    public ushort SchemaVersion { get; set; }
    public byte? UnresolvedCleanup { get; set; }
    public string History { get; set; } = null!;
    public byte[] ContentSha256 { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DetectionRunEntity DetectionRun { get; set; } = null!;
    public ICollection<ReportAssessmentEntity> ReportAssessments { get; set; } = [];
}
