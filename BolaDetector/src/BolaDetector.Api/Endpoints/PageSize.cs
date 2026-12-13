using System.Globalization;
using BolaDetector.Application;

namespace BolaDetector.Api.Endpoints;

internal static class PageSize
{
    internal static bool TryRead(IQueryCollection query, out int limit)
    {
        limit = ProjectPageQuery.DefaultLimit;
        return !query.TryGetValue("limit", out var value) ||
            (value.Count == 1 && int.TryParse(value[0], NumberStyles.None, CultureInfo.InvariantCulture, out limit) &&
             limit is >= 1 and <= ProjectPageQuery.MaximumLimit);
    }
}
