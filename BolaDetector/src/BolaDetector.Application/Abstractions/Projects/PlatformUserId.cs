using System.Diagnostics.CodeAnalysis;

namespace BolaDetector.Application;

public static class PlatformUserId
{
    public static bool IsValid([NotNullWhen(true)] string? id) =>
        id is { Length: > 0 and <= 255 } && !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsControl);
}
