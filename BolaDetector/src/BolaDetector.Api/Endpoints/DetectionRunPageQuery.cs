using System.Buffers.Binary;
using BolaDetector.Application;
using Microsoft.AspNetCore.WebUtilities;

namespace BolaDetector.Api.Endpoints;

internal static class DetectionRunPageQuery
{
    private static readonly HashSet<string> Keys = new(StringComparer.OrdinalIgnoreCase)
        { "limit", "cursor", "status", "configurationVersion" };
    private const int CursorSize = 46;

    internal static DetectionRunQuery? Parse(Guid project, IQueryCollection query)
    {
        if (query.Any(entry => !Keys.Contains(entry.Key) || entry.Value.Count != 1))
            return null;

        if (!PageSize.TryRead(query, out var limit))
            return null;

        var status = query.TryGetValue("status", out var filter) ? filter[0] ?? "" : null;
        if (status is not null && DetectionRunQuery.StatusCode(status) == 0)
            return null;
        uint? version = null;
        if (query.TryGetValue("configurationVersion", out var configuration))
        {
            if (!ProjectVersionAccess.TryVersion(configuration[0], out var number))
                return null;
            version = number;
        }

        DetectionRunBoundary? after = null;
        if (query.TryGetValue("cursor", out var value))
        {
            after = Decode(value[0], project, status, version);
            if (after is null)
                return null;
        }

        return new(limit, status, version, after);
    }

    internal static string Encode(Guid project, DetectionRunQuery query, DetectionRunBoundary boundary)
    {
        var bytes = new byte[CursorSize];
        bytes[0] = 1;
        bytes[1] = DetectionRunQuery.StatusCode(query.Status);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(2, 4), query.ConfigurationVersion ?? 0);
        project.TryWriteBytes(bytes.AsSpan(6, 16), bigEndian: true, out _);
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(22, 8), boundary.CreatedAt.Ticks);
        boundary.RunId.TryWriteBytes(bytes.AsSpan(30), bigEndian: true, out _);
        return WebEncoders.Base64UrlEncode(bytes);
    }

    private static DetectionRunBoundary? Decode(string? value, Guid project, string? status, uint? version)
    {
        Span<byte> bytes = stackalloc byte[CursorSize];
        if (!PageCursor.TryDecode(value, bytes) || bytes[1] != DetectionRunQuery.StatusCode(status) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes[2..6]) != (version ?? 0) ||
            new Guid(bytes[6..22], bigEndian: true) != project ||
            !PageCursor.TryReadBoundary(bytes[22..], out var createdAt, out var id))
            return null;

        return new(createdAt, id);
    }
}
