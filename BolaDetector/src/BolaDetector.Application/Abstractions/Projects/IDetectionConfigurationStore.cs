using System.Collections.Immutable;

namespace BolaDetector.Application;

public sealed record ConfigurationInput(ushort SchemaVersion, uint AuthorizationModelVersion, uint? OpenApiSpecificationVersion, string Json);
public sealed record PreparedManagedConfiguration(ConfigurationInput Input, ValidatedDetectionConfiguration Model, ImmutableArray<byte> Digest);
public sealed record ConfigurationVersion(Guid ProjectId, uint Version, ushort SchemaVersion, uint AuthorizationModelVersion,
    uint? OpenApiSpecificationVersion, DateTime CreatedAt, string ContentSha256);
public sealed record StoredConfiguration(ConfigurationVersion Version, string Json);
public sealed record ConfigurationVersionPage(IReadOnlyList<ConfigurationVersion> Items, uint? NextBeforeVersion);
public enum ConfigurationWriteStatus { Valid, Invalid, DependencyMissing, Missing, Archived, Existing, Created, Conflict, Exhausted }
public sealed record ConfigurationWriteResult(ConfigurationWriteStatus Status, ConfigurationVersion? Version = null,
    IReadOnlyList<ConfigurationValidationError>? Errors = null);

public interface IDetectionConfigurationStore
{
    Task<ConfigurationWriteResult> AppendAsync(string owner, Guid project, PreparedManagedConfiguration input, CancellationToken token);
    Task<IReadOnlyList<ConfigurationVersion>> ReadVersionsAsync(string owner, Guid project, uint? before, int take, CancellationToken token);
    Task<StoredConfiguration?> ReadAsync(string owner, Guid project, uint version, CancellationToken token);
}

public interface IManagedConfigurationParser
{
    OpenApiMappingConfiguration ParseMapping(string json, CancellationToken token);
    bool MatchesModel(string configuration, string model);
}
