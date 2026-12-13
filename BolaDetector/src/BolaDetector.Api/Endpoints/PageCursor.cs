using System.Buffers.Binary;
using BolaDetector.Application;
using Microsoft.AspNetCore.WebUtilities;

namespace BolaDetector.Api.Endpoints;

internal static class PageCursor
{
    // Both wire formats start with a version and end with UTC ticks and a big-endian UUID.
    internal static bool TryDecode(string? value, Span<byte> bytes)
    {
        if (value is null || value.Length != (bytes.Length * 8 + 5) / 6)
            return false;

        Span<char> padded = stackalloc char[(value.Length + 3) / 4 * 4];
        value.AsSpan().CopyTo(padded);
        padded[value.Length..].Fill('=');
        padded.Replace('-', '+');
        padded.Replace('_', '/');
        return Convert.TryFromBase64Chars(padded, bytes, out var written) &&
            written == bytes.Length && bytes[0] == 1 && WebEncoders.Base64UrlEncode(bytes) == value;
    }

    internal static bool TryReadBoundary(ReadOnlySpan<byte> bytes, out DateTime createdAt, out Guid id)
    {
        createdAt = default;
        id = new Guid(bytes[8..], bigEndian: true);
        var ticks = BinaryPrimitives.ReadInt64BigEndian(bytes);
        if (ticks < 0 || ticks > DateTime.MaxValue.Ticks)
            return false;

        createdAt = new DateTime(ticks, DateTimeKind.Utc);
        return PageBoundary.IsValid(createdAt, id);
    }
}
