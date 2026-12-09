using System.Collections.Immutable;

namespace BolaDetector.Application;

public interface IProjectPersistence
{
    Task CreateAsync(string trustedOwnerId, Guid projectId, string name, DateTime createdAt, CancellationToken cancellationToken);

    Task AppendVersionsAsync(string trustedOwnerId, Guid projectId, PreparedProjectVersions versions, CancellationToken cancellationToken);
}

public sealed record PreparedProjectVersions(
    uint Version, string? SpecificationFormat, ImmutableArray<byte> Specification,
    ushort ModelSchemaVersion, string ModelJson, ushort ConfigurationSchemaVersion,
    string ConfigurationJson, DateTime CreatedAt);
