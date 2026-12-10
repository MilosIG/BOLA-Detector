using System.Security.Cryptography;
using System.Text;
using BolaDetector.Application;
using Microsoft.EntityFrameworkCore;
using static BolaDetector.Infrastructure.Persistence.PreparedPersistenceInput;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class EfDetectionConfigurationStore(IDbContextFactory<BolaDbContext> contexts, TimeProvider clock) : IDetectionConfigurationStore
{
    public async Task<ConfigurationWriteResult> AppendAsync(string owner, Guid project, PreparedManagedConfiguration prepared, CancellationToken token)
    {
        var input = prepared.Input;
        var key = Key(project);
        var digest = prepared.Digest.ToArray();
        await using var context = await contexts.CreateDbContextAsync(token);
        await using var transaction = await ProjectRowLock.BeginAsync(context, token);
        var owned = await ProjectRowLock.FindOwnedAsync(context, key, owner, token);
        if (owned is null)
            return new(ConfigurationWriteStatus.Missing);
        if (owned.ArchivedAt is not null)
            return new(ConfigurationWriteStatus.Archived);

        if (!await context.Set<AuthorizationModelVersionEntity>().AnyAsync(row => row.ProjectId == key &&
                row.VersionNo == input.AuthorizationModelVersion, token) ||
            (input.OpenApiSpecificationVersion is { } specification &&
                !await context.Set<OpenapiSpecificationVersionEntity>().AnyAsync(row => row.ProjectId == key &&
                    row.VersionNo == specification, token)))
            return new(ConfigurationWriteStatus.DependencyMissing);

        var scope = context.Set<DetectionConfigurationVersionEntity>().AsNoTracking().Where(row => row.ProjectId == key);
        var sameSchema = scope.Where(row => row.SchemaVersion == input.SchemaVersion);
        var existing = await sameSchema.SingleOrDefaultAsync(row => row.ContentSha256 == digest, token);
        if (existing is not null)
            return Matches(existing, input) ? new(ConfigurationWriteStatus.Existing, Summary(project, existing)) :
                new(ConfigurationWriteStatus.Conflict);

        var legacyDigest = SHA256.HashData(Encoding.UTF8.GetBytes(input.Json));
        var legacy = await sameSchema.SingleOrDefaultAsync(row => row.ContentSha256 == legacyDigest, token);
        if (legacy is not null && SameDependencies(legacy, input))
            return Matches(legacy, input) ? new(ConfigurationWriteStatus.Existing, Summary(project, legacy)) :
                new(ConfigurationWriteStatus.Conflict);

        var latest = await scope.MaxAsync(row => (uint?)row.VersionNo, token) ?? 0;
        if (latest == uint.MaxValue)
            return new(ConfigurationWriteStatus.Exhausted);

        var now = clock.GetUtcNow().UtcDateTime;
        var created = new DetectionConfigurationVersionEntity
        {
            ProjectId = key,
            VersionNo = latest + 1,
            SchemaVersion = input.SchemaVersion,
            AuthorizationVersionNo = input.AuthorizationModelVersion,
            OpenapiVersionNo = input.OpenApiSpecificationVersion,
            Configuration = input.Json,
            ContentSha256 = digest,
            CreatedAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond))
        };
        context.Add(created);
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(ConfigurationWriteStatus.Created, Summary(project, created));
    }

    public async Task<IReadOnlyList<ConfigurationVersion>> ReadVersionsAsync(string owner, Guid project, uint? before, int take,
        CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(take, ProjectPageQuery.MaximumLimit + 1);
        await using var context = await contexts.CreateDbContextAsync(token);
        var rows = await Owned(context, owner, project).Where(row => before == null || row.VersionNo < before)
            .OrderByDescending(row => row.VersionNo).Take(take)
            .Select(row => new DetectionConfigurationVersionEntity
            {
                VersionNo = row.VersionNo,
                SchemaVersion = row.SchemaVersion,
                AuthorizationVersionNo = row.AuthorizationVersionNo,
                OpenapiVersionNo = row.OpenapiVersionNo,
                CreatedAt = row.CreatedAt,
                ContentSha256 = row.ContentSha256
            }).ToListAsync(token);
        return rows.Select(row => Summary(project, row)).ToArray();
    }

    public async Task<StoredConfiguration?> ReadAsync(string owner, Guid project, uint version, CancellationToken token)
    {
        await using var context = await contexts.CreateDbContextAsync(token);
        var row = await Owned(context, owner, project).SingleOrDefaultAsync(row => row.VersionNo == version, token);
        return row is null ? null : new(Summary(project, row), row.Configuration);
    }

    internal static bool Matches(DetectionConfigurationVersionEntity row, ConfigurationInput input) =>
        SameDependencies(row, input) && AuthorizationModelRows.Matches(row.Configuration, input.Json);

    private static bool SameDependencies(DetectionConfigurationVersionEntity row, ConfigurationInput input) =>
        row.AuthorizationVersionNo == input.AuthorizationModelVersion && row.OpenapiVersionNo == input.OpenApiSpecificationVersion;

    private static IQueryable<DetectionConfigurationVersionEntity> Owned(BolaDbContext context, string owner, Guid project)
    {
        var key = Key(project);
        return context.Set<DetectionConfigurationVersionEntity>().AsNoTracking()
            .Where(row => row.ProjectId == key && row.Project.OwnerUserId == owner);
    }

    private static ConfigurationVersion Summary(Guid project, DetectionConfigurationVersionEntity row) =>
        new(project, row.VersionNo, row.SchemaVersion, row.AuthorizationVersionNo, row.OpenapiVersionNo,
            DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc), Convert.ToHexString(row.ContentSha256).ToLowerInvariant());
}
