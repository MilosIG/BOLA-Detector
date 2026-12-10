using Microsoft.EntityFrameworkCore;

namespace BolaDetector.Infrastructure.Persistence;

internal static class OpenApiVersionRows
{
    internal static Task<OpenapiSpecificationVersionEntity?> FindByDigestAsync(BolaDbContext context, byte[] key, byte[] digest,
        CancellationToken token) => context.Set<OpenapiSpecificationVersionEntity>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.ProjectId == key && row.ContentSha256 == digest, token);

    internal static bool Matches(OpenapiSpecificationVersionEntity row, string format, byte[] content) =>
        string.Equals(row.MediaType, format, StringComparison.Ordinal) && row.Content.AsSpan().SequenceEqual(content);
}
