namespace BolaDetector.Application;

public static class PageBoundary
{
    // Both project and run listings use MySQL datetime(6) plus a stable UUID tie-breaker.
    public static bool IsValid(DateTime createdAt, Guid id) =>
        id != Guid.Empty && createdAt.Kind == DateTimeKind.Utc && createdAt.Year >= 1000 &&
        createdAt.Ticks % TimeSpan.TicksPerMicrosecond == 0;
}
