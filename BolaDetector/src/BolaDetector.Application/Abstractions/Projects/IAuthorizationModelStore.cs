using System.Collections.Immutable;

namespace BolaDetector.Application;

public interface IAuthorizationModelParser
{
    ValidatedDetectionConfiguration Parse(string model, CancellationToken cancellationToken);
}

public interface IAuthorizationModelStore
{
    Task<ModelWriteResult> AppendAsync(string trustedOwnerId, Guid projectId, PreparedAuthorizationModel model, CancellationToken token);
    Task<IReadOnlyList<ModelVersion>> ReadVersionsAsync(string trustedOwnerId, Guid projectId, uint? beforeVersion, int take, CancellationToken token);
    Task<StoredAuthorizationModel?> ReadAsync(string trustedOwnerId, Guid projectId, uint version, CancellationToken token);
}

public sealed record PreparedAuthorizationModel(ushort SchemaVersion, string Json, ImmutableArray<byte> Digest);
public sealed record ModelVersion(Guid ProjectId, uint Version, ushort SchemaVersion, DateTime CreatedAt, string ContentSha256);
public sealed record StoredAuthorizationModel(ModelVersion Version, string Json);
public sealed record ModelVersionPage(IReadOnlyList<ModelVersion> Items, uint? NextBeforeVersion);
public enum ModelWriteStatus { Missing, Archived, Invalid, Existing, Created, Conflict, Exhausted }
public sealed record ModelWriteResult(ModelWriteStatus Status, ModelVersion? Version = null,
    IReadOnlyList<ConfigurationValidationError>? Errors = null);
