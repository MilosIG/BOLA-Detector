namespace BolaDetector.Infrastructure.Persistence;

internal sealed class DetectionConfigurationVersionEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public uint VersionNo { get; set; }
    public uint? OpenapiVersionNo { get; set; }
    public uint AuthorizationVersionNo { get; set; }
    public ushort SchemaVersion { get; set; }
    public string Configuration { get; set; } = null!;
    public byte[] ContentSha256 { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public AuthorizationModelVersionEntity AuthorizationModelVersion { get; set; } = null!;
    public ICollection<DetectionRunEntity> DetectionRuns { get; set; } = [];
    public OpenapiSpecificationVersionEntity? OpenapiSpecificationVersion { get; set; }
    public ProjectEntity Project { get; set; } = null!;
}
