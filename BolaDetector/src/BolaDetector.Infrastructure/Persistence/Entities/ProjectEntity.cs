namespace BolaDetector.Infrastructure.Persistence;

internal sealed class ProjectEntity
{
    public byte[] ProjectId { get; set; } = null!;
    public string OwnerUserId { get; set; } = null!;
    public string Name { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DateTime? ArchivedAt { get; set; }
    public ICollection<AuthorizationModelVersionEntity> AuthorizationModelVersions { get; set; } = [];
    public ICollection<DetectionConfigurationVersionEntity> DetectionConfigurationVersions { get; set; } = [];
    public ICollection<DetectionRunEntity> DetectionRuns { get; set; } = [];
    public ICollection<OpenapiSpecificationVersionEntity> OpenapiSpecificationVersions { get; set; } = [];
    public ICollection<ReplayArtifactEntity> ReplayArtifacts { get; set; } = [];
}
