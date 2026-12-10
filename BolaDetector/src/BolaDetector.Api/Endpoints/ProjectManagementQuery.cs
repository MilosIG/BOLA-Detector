using System.Buffers.Binary;
using System.Globalization;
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
            query["view"][0] != "managed")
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
        var limit = ProjectPageQuery.DefaultLimit;
        if (state is null ||
            (query.TryGetValue("limit", out var input) &&
             !int.TryParse(input[0], NumberStyles.None, CultureInfo.InvariantCulture, out limit)))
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

        try
        {
            return new(state.Value, limit, after);
        }
        catch (ArgumentException)
        {
            return null;
        }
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
        if (value is not { Length: 35 })
        {
            return null;
        }

        try
        {
            var bytes = WebEncoders.Base64UrlDecode(value);
            if (bytes.Length != CursorSize || bytes[0] != 1 || bytes[1] != (byte)state ||
                WebEncoders.Base64UrlEncode(bytes) != value)
            {
                return null;
            }

            var createdAt = new DateTime(BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(2, 8)), DateTimeKind.Utc);
            return new(createdAt, new Guid(bytes.AsSpan(10), bigEndian: true));
        }
        catch (Exception failure) when (failure is FormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
