using System.Text.Json;

namespace BolaDetector.Infrastructure;

internal static class BoundedJsonResponse
{
    private const int MaximumBodyBytes = 64 * 1024;

    public static async Task<JsonDocument?> ReadAsync(HttpContent content, CancellationToken cancellationToken)
    {
        using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var bytes = new byte[4096];
        int count;
        while ((count = await stream.ReadAsync(bytes, cancellationToken)) > 0)
        {
            if (buffer.Length + count > MaximumBodyBytes)
                return null;
            buffer.Write(bytes, 0, count);
        }

        return JsonDocument.Parse(buffer.ToArray());
    }
}
