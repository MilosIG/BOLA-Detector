namespace BolaDetector.Infrastructure.Persistence;

internal sealed class AuthorizationModelVersionEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public uint VersionNo { get; set; }
    public ushort SchemaVersion { get; set; }
    public string Model { get; set; } = null!;
    public byte[] ContentSha256 { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public ICollection<DetectionConfigurationVersionEntity> DetectionConfigurationVersions { get; set; } = [];
    public ProjectEntity Project { get; set; } = null!;
}
