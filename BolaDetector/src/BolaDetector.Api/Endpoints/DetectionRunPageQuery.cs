using System.Buffers.Binary;
using System.Globalization;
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

        var limit = ProjectPageQuery.DefaultLimit;
        if (query.TryGetValue("limit", out var size) &&
            !int.TryParse(size[0], NumberStyles.None, CultureInfo.InvariantCulture, out limit))
            return null;

        var status = query.TryGetValue("status", out var filter) ? filter[0] ?? "" : null;
        uint? version = null;
        if (query.TryGetValue("configurationVersion", out var configuration))
        {
            if (!ProjectVersionAccess.TryVersion(configuration[0], out var number))
                return null;
            version = number;
        }

        try
        {
            var after = query.TryGetValue("cursor", out var value) ? Decode(value[0], project, status, version) : null;
            return new(limit, status, version, after);
        }
        catch (Exception failure) when (failure is ArgumentException or FormatException)
        {
            return null;
        }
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

    private static DetectionRunBoundary Decode(string? value, Guid project, string? status, uint? version)
    {
        if (value is not { Length: 62 })
            throw new FormatException("Invalid cursor length.");

        var bytes = WebEncoders.Base64UrlDecode(value);
        if (bytes.Length != CursorSize || bytes[0] != 1 || bytes[1] != DetectionRunQuery.StatusCode(status) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2, 4)) != (version ?? 0) ||
            new Guid(bytes.AsSpan(6, 16), bigEndian: true) != project || WebEncoders.Base64UrlEncode(bytes) != value)
            throw new FormatException("Invalid cursor binding.");

        return new(new DateTime(BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(22, 8)), DateTimeKind.Utc),
            new Guid(bytes.AsSpan(30), bigEndian: true));
    }
}
