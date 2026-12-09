namespace BolaDetector.Infrastructure.Persistence;

internal sealed class ReplayArtifactEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public string ArtifactId { get; set; } = null!;
    public ushort ArtifactVersion { get; set; }
    public byte[] CanonicalBytes { get; set; } = null!;
    public byte[] PayloadSha256 { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public ProjectEntity Project { get; set; } = null!;
    public ICollection<ReportReplayResultEntity> ReportReplayResults { get; set; } = [];
}
