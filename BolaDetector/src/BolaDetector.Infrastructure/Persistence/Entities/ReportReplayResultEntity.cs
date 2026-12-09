namespace BolaDetector.Infrastructure.Persistence;

internal sealed class ReportReplayResultEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public byte[] RunId { get; set; } = null!;
    public byte[] ReportId { get; set; } = null!;
    public uint ResultNo { get; set; }
    public string? ArtifactId { get; set; }
    public string? OriginalEntryKind { get; set; }
    public uint? OriginalEntryNo { get; set; }
    public string Outcome { get; set; } = null!;
    public string? OriginalVerdict { get; set; }
    public string? CalculatedVerdict { get; set; }
    public string Details { get; set; } = null!;
    public DetectionReportEntity DetectionReport { get; set; } = null!;
    public ReplayArtifactEntity? ReplayArtifact { get; set; }
    public ReportAssessmentEntity? ReportAssessment { get; set; }
}
