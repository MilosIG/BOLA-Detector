using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BolaDetector.Infrastructure.Persistence;

internal static class ProjectRowLock
{
    internal static Task<IDbContextTransaction> BeginAsync(BolaDbContext context, CancellationToken token) =>
        context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);

    internal static Task<ProjectEntity?> FindOwnedAsync(BolaDbContext context, byte[] key, string ownerId, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        return FindAsync(context, $"""
            SELECT project_id, owner_user_id, name, created_at, archived_at
            FROM projects
            WHERE project_id = {key} AND owner_user_id = {ownerId}
            FOR UPDATE
            """, token);
    }

    // Reserved for the trusted lifecycle store. The public owner-scoped path uses FindOwnedAsync.
    internal static Task<ProjectEntity?> FindForLifecycleAsync(BolaDbContext context, byte[] key, CancellationToken token) =>
        FindAsync(context, $"""
            SELECT project_id, owner_user_id, name, created_at, archived_at
            FROM projects
            WHERE project_id = {key}
            FOR UPDATE
            """, token);

    private static async Task<ProjectEntity?> FindAsync(BolaDbContext context, FormattableString query, CancellationToken token)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Project locking requires a transaction.");
        }

        var rows = await context.Projects.FromSqlInterpolated(query).AsNoTracking().ToListAsync(token);
        return rows.SingleOrDefault();
    }

    internal static async Task RequireActiveOwnerAsync(BolaDbContext context, byte[] key, string ownerId, CancellationToken token)
    {
        var project = await FindOwnedAsync(context, key, ownerId, token);
        if (project is null || project.ArchivedAt is not null)
        {
            throw new UnauthorizedAccessException("The active project is unavailable in the caller's scope.");
        }
    }
}
