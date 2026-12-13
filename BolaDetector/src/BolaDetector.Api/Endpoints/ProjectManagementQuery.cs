using System.Buffers.Binary;
using BolaDetector.Application;
using Microsoft.AspNetCore.WebUtilities;

namespace BolaDetector.Api.Endpoints;

internal static class ProjectManagementQuery
{
    private static readonly HashSet<string> Keys = new(StringComparer.OrdinalIgnoreCase) { "view", "state", "limit", "cursor" };
    private const int CursorSize = 26;

    internal static ProjectPageQuery? Parse(IQueryCollection query)
    {
        if (query.Any(parameter => !Keys.Contains(parameter.Key) || parameter.Value.Count != 1) ||
            !query.TryGetValue("view", out var view) || view[0] != "managed")
        {
            return null;
        }

        var state = (query.TryGetValue("state", out var filter) ? filter[0] : "all") switch
        {
            "all" => ProjectStateFilter.All,
            "active" => ProjectStateFilter.Active,
            "archived" => ProjectStateFilter.Archived,
            _ => (ProjectStateFilter?)null
        };
        if (state is null || !PageSize.TryRead(query, out var limit))
        {
            return null;
        }

        ProjectPageBoundary? after = null;
        if (query.TryGetValue("cursor", out var cursor))
        {
            after = Decode(cursor[0], state.Value);
            if (after is null)
            {
                return null;
            }
        }

        return new(state.Value, limit, after);
    }

    internal static string Encode(ProjectPageBoundary boundary, ProjectStateFilter state)
    {
        var bytes = new byte[CursorSize];
        bytes[0] = 1;
        bytes[1] = (byte)state;
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(2, 8), boundary.CreatedAt.Ticks);
        boundary.Id.TryWriteBytes(bytes.AsSpan(10), bigEndian: true, out _);
        return WebEncoders.Base64UrlEncode(bytes);
    }

    private static ProjectPageBoundary? Decode(string? value, ProjectStateFilter state)
    {
        Span<byte> bytes = stackalloc byte[CursorSize];
        if (!PageCursor.TryDecode(value, bytes) || bytes[1] != (byte)state ||
            !PageCursor.TryReadBoundary(bytes[2..], out var createdAt, out var id))
            return null;

        return new(createdAt, id);
    }
}
