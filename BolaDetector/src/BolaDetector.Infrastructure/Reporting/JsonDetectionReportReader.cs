using System.Text.Json;
using BolaDetector.Application;

namespace BolaDetector.Infrastructure;

public static class JsonDetectionReportReader
{
    public static async Task<DetectionReport> ReadAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var report = await JsonSerializer.DeserializeAsync<DetectionReport>(stream, DetectionJson.CreateOptions(), cancellationToken);
        return report is { Results: not null } && report.Results.All(result => result is { Response: not null })
            ? report : throw new JsonException("A detection report with scenario observations is required.");
    }
}
