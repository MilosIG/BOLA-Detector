using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace BolaDetector.Infrastructure.Persistence;

internal static class PreparedPersistenceInput
{
    internal static byte[] Key(Guid id) =>
        id != Guid.Empty ? id.ToByteArray(bigEndian: true) : throw new ArgumentException("Persistence identifiers must be non-empty.");

    internal static DateTime Utc(DateTime value) =>
        value.Kind == DateTimeKind.Utc && value.Ticks % 10 == 0
            ? value
            : throw new ArgumentException("Persistence timestamps must be UTC with at most microsecond precision.");

    internal static DateTime? Utc(DateTime? value) => value is { } timestamp ? Utc(timestamp) : null;

    internal static string ObjectJson(string value)
    {
        using var document = JsonDocument.Parse(value);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Expected a JSON object.");
        }

        return value;
    }

    internal static string Token(string value, params string[] supported) =>
        supported.Contains(value, StringComparer.Ordinal) ? value : throw new ArgumentException("Unsupported persistence token.");

    internal static ImmutableArray<T> Initialized<T>(ImmutableArray<T> value) =>
        !value.IsDefault ? value : throw new ArgumentException("Persistence collections must be initialized.");

    internal static async Task RequireOwnerAsync(BolaDbContext context, byte[] projectId, string ownerId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (!await context.Projects.AnyAsync(project =>
            project.ProjectId == projectId && project.OwnerUserId == ownerId && project.ArchivedAt == null, cancellationToken))
        {
            throw new UnauthorizedAccessException("The active project is unavailable in the caller's scope.");
        }
    }
}
