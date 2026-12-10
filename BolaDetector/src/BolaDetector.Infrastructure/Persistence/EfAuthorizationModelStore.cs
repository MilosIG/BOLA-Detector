using BolaDetector.Application;
using Microsoft.EntityFrameworkCore;
using static BolaDetector.Infrastructure.Persistence.PreparedPersistenceInput;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class EfAuthorizationModelStore(IDbContextFactory<BolaDbContext> contexts, TimeProvider clock) : IAuthorizationModelStore
{
    public async Task<ModelWriteResult> AppendAsync(string trustedOwnerId, Guid projectId, PreparedAuthorizationModel model, CancellationToken token)
    {
        var key = Key(projectId);
        var digest = model.Digest.ToArray();
        await using var context = await contexts.CreateDbContextAsync(token);
        await using var transaction = await ProjectRowLock.BeginAsync(context, token);
        var project = await ProjectRowLock.FindOwnedAsync(context, key, trustedOwnerId, token);
        if (project is null)
        {
            return new(ModelWriteStatus.Missing);
        }

        if (project.ArchivedAt is not null)
        {
            return new(ModelWriteStatus.Archived);
        }

        var existing = await AuthorizationModelRows.FindAsync(context, key, model.SchemaVersion, digest, token);
        if (existing is not null)
        {
            return AuthorizationModelRows.Matches(existing.Model, model.Json)
                ? new(ModelWriteStatus.Existing, Summary(projectId, existing.VersionNo, existing.SchemaVersion, existing.CreatedAt, digest))
                : new(ModelWriteStatus.Conflict);
        }

        var latest = await context.Set<AuthorizationModelVersionEntity>().Where(row => row.ProjectId == key)
            .MaxAsync(row => (uint?)row.VersionNo, token) ?? 0;
        if (latest == uint.MaxValue)
        {
            return new(ModelWriteStatus.Exhausted);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var row = new AuthorizationModelVersionEntity
        {
            ProjectId = key,
            VersionNo = latest + 1,
            SchemaVersion = model.SchemaVersion,
            Model = model.Json,
            ContentSha256 = digest,
            CreatedAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond))
        };
        context.Add(row);
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(ModelWriteStatus.Created, Summary(projectId, row.VersionNo, row.SchemaVersion, row.CreatedAt, digest));
    }

    public async Task<IReadOnlyList<ModelVersion>> ReadVersionsAsync(string trustedOwnerId, Guid projectId, uint? beforeVersion,
        int take, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(take, ProjectPageQuery.MaximumLimit + 1);
        await using var context = await contexts.CreateDbContextAsync(token);
        var query = Owned(context, trustedOwnerId, projectId);
        if (beforeVersion is { } boundary)
        {
            query = query.Where(row => row.VersionNo < boundary);
        }

        var rows = await query.OrderByDescending(row => row.VersionNo).Take(take)
            .Select(row => new { row.VersionNo, row.SchemaVersion, row.CreatedAt, row.ContentSha256 }).ToListAsync(token);
        return rows.Select(row => Summary(projectId, row.VersionNo, row.SchemaVersion, row.CreatedAt, row.ContentSha256)).ToArray();
    }

    public async Task<StoredAuthorizationModel?> ReadAsync(string trustedOwnerId, Guid projectId, uint version, CancellationToken token)
    {
        await using var context = await contexts.CreateDbContextAsync(token);
        var row = await Owned(context, trustedOwnerId, projectId).Where(row => row.VersionNo == version)
            .Select(row => new { row.VersionNo, row.SchemaVersion, row.CreatedAt, row.ContentSha256, row.Model }).SingleOrDefaultAsync(token);
        return row is null ? null : new(Summary(projectId, row.VersionNo, row.SchemaVersion, row.CreatedAt, row.ContentSha256), row.Model);
    }

    private static IQueryable<AuthorizationModelVersionEntity> Owned(BolaDbContext context, string ownerId, Guid projectId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        var key = Key(projectId);
        return context.Set<AuthorizationModelVersionEntity>().AsNoTracking()
            .Where(row => row.ProjectId == key && row.Project.OwnerUserId == ownerId);
    }

    private static ModelVersion Summary(Guid project, uint version, ushort schema, DateTime created, byte[] digest) =>
        new(project, version, schema, DateTime.SpecifyKind(created, DateTimeKind.Utc), Convert.ToHexString(digest).ToLowerInvariant());
}
