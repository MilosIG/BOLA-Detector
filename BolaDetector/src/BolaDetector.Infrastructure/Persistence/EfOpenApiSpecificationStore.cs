using System.Security.Cryptography;
using BolaDetector.Application;
using Microsoft.EntityFrameworkCore;
using static BolaDetector.Infrastructure.Persistence.PreparedPersistenceInput;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class EfOpenApiSpecificationStore(IDbContextFactory<BolaDbContext> contexts, TimeProvider clock)
    : IOpenApiSpecificationStore
{
    public async Task<SpecificationUploadResult> AppendAsync(string trustedOwnerId, Guid projectId, PreparedOpenApiSpecification specification,
        CancellationToken cancellationToken)
    {
        var key = Key(projectId);
        var content = specification.Content.ToArray();
        var digest = specification.Digest.ToArray();
        var format = specification.Format switch
        {
            OpenApiDocumentFormat.Json => "json",
            OpenApiDocumentFormat.Yaml => "yaml",
            _ => throw new ArgumentOutOfRangeException(nameof(specification))
        };
        if (content.Length is < 1 or > ManageOpenApiSpecifications.MaximumBytes ||
            !SHA256.HashData(content).AsSpan().SequenceEqual(digest))
        {
            throw new ArgumentException("Invalid prepared OpenAPI content.", nameof(specification));
        }

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProjectRowLock.BeginAsync(context, cancellationToken);
        var project = await ProjectRowLock.FindOwnedAsync(context, key, trustedOwnerId, cancellationToken);
        if (project is null)
        {
            return new(SpecificationUploadStatus.Missing);
        }

        if (project.ArchivedAt is not null)
        {
            return new(SpecificationUploadStatus.Archived);
        }

        var existing = await OpenApiVersionRows.FindByDigestAsync(context, key, digest, cancellationToken);
        if (existing is not null)
        {
            return OpenApiVersionRows.Matches(existing, format, content)
                ? new(SpecificationUploadStatus.Existing, Summary(projectId, existing.VersionNo, existing.CreatedAt,
                    existing.ContentSha256, existing.MediaType, existing.Content.Length))
                : new(SpecificationUploadStatus.Conflict);
        }

        var latest = await context.Set<OpenapiSpecificationVersionEntity>().Where(row => row.ProjectId == key)
            .MaxAsync(row => (uint?)row.VersionNo, cancellationToken) ?? 0;
        if (latest == uint.MaxValue)
        {
            return new(SpecificationUploadStatus.Exhausted);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var createdAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        var version = latest + 1;
        context.Add(new OpenapiSpecificationVersionEntity
        {
            ProjectId = key,
            VersionNo = version,
            MediaType = format,
            Content = content,
            ContentSha256 = digest,
            CreatedAt = createdAt
        });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(SpecificationUploadStatus.Created, Summary(projectId, version, createdAt, digest, format, content.Length));
    }

    public async Task<IReadOnlyList<SpecificationVersion>> ReadVersionsAsync(string trustedOwnerId, Guid projectId, uint? beforeVersion,
        int take, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(take, ProjectPageQuery.MaximumLimit + 1);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var query = OwnedVersions(context, trustedOwnerId, projectId);
        if (beforeVersion is { } boundary)
        {
            query = query.Where(row => row.VersionNo < boundary);
        }

        var rows = await Metadata(query.OrderByDescending(row => row.VersionNo).Take(take)).ToListAsync(cancellationToken);
        return rows.Select(row => Summary(projectId, row.Version, row.CreatedAt, row.Digest, row.Format, row.Length)).ToArray();
    }

    public async Task<SpecificationVersion?> ReadVersionAsync(string trustedOwnerId, Guid projectId, uint version,
        CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var row = await Metadata(OwnedVersions(context, trustedOwnerId, projectId).Where(row => row.VersionNo == version))
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : Summary(projectId, row.Version, row.CreatedAt, row.Digest, row.Format, row.Length);
    }

    public async Task<SpecificationContent?> ReadContentAsync(string trustedOwnerId, Guid projectId, uint version,
        CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var row = await OwnedVersions(context, trustedOwnerId, projectId).Where(row => row.VersionNo == version)
            .Select(row => new { row.Content, row.ContentSha256, row.MediaType }).SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        if (!SHA256.HashData(row.Content).AsSpan().SequenceEqual(row.ContentSha256) || row.MediaType is not ("json" or "yaml"))
        {
            throw new InvalidOperationException("Stored OpenAPI content failed its integrity check.");
        }

        return new(row.Content, row.MediaType);
    }

    private static IQueryable<OpenapiSpecificationVersionEntity> OwnedVersions(BolaDbContext context, string ownerId, Guid projectId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        var key = Key(projectId);
        return context.Set<OpenapiSpecificationVersionEntity>().AsNoTracking()
            .Where(row => row.ProjectId == key && row.Project.OwnerUserId == ownerId);
    }

    private static IQueryable<VersionRow> Metadata(IQueryable<OpenapiSpecificationVersionEntity> rows) =>
        rows.Select(row => new VersionRow(row.VersionNo, row.CreatedAt, row.ContentSha256, row.MediaType, row.Content.Length));

    private static SpecificationVersion Summary(Guid id, uint version, DateTime createdAt, byte[] digest, string format, int length) =>
        new(id, version, DateTime.SpecifyKind(createdAt, DateTimeKind.Utc), Convert.ToHexString(digest).ToLowerInvariant(), format, length);

    private sealed record VersionRow(uint Version, DateTime CreatedAt, byte[] Digest, string Format, int Length);
}
