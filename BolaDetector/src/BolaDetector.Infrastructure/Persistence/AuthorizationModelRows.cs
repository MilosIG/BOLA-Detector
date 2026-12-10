using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace BolaDetector.Infrastructure.Persistence;

internal static class AuthorizationModelRows
{
    internal static Task<AuthorizationModelVersionEntity?> FindAsync(BolaDbContext context, byte[] key, ushort schema, byte[] digest,
        CancellationToken token) => context.Set<AuthorizationModelVersionEntity>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.ProjectId == key && row.SchemaVersion == schema && row.ContentSha256 == digest, token);

    internal static bool Matches(string stored, string submitted)
    {
        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(stored), JsonNode.Parse(submitted));
        }
        catch (Exception failure) when (failure is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}
