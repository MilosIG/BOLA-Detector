namespace BolaDetector.Infrastructure.Persistence;

internal sealed class DetectionReportEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public byte[] RunId { get; set; } = null!;
    public byte[] ReportId { get; set; } = null!;
    public ushort SchemaVersion { get; set; }
    public string? SourceReportId { get; set; }
    public string IngestionKey { get; set; } = null!;
    public byte[] RequestSha256 { get; set; } = null!;
    public string Report { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DetectionRunEntity DetectionRun { get; set; } = null!;
    public ICollection<ReportAssessmentEntity> ReportAssessments { get; set; } = [];
    public ICollection<ReportReplayResultEntity> ReportReplayResults { get; set; } = [];
}
