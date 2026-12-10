using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BolaDetector.Infrastructure.Persistence;

internal static class ProjectRowLock
{
    internal static Task<IDbContextTransaction> BeginAsync(BolaDbContext context, CancellationToken token) =>
        context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);

    internal static async Task<ProjectEntity?> FindOwnedAsync(BolaDbContext context, byte[] key, string ownerId, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Project locking requires a transaction.");
        }

        var rows = await context.Projects.FromSqlInterpolated($"""
            SELECT project_id, owner_user_id, name, created_at, archived_at
            FROM projects
            WHERE project_id = {key} AND owner_user_id = {ownerId}
            FOR UPDATE
            """).AsNoTracking().ToListAsync(token);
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
