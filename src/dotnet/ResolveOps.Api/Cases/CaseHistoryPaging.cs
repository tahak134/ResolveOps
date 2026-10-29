using System.Globalization;

namespace ResolveOps.Api.Cases;

internal static class CaseHistoryPaging
{
    internal static bool Valid(long? afterSequence, int? limit) =>
        (afterSequence ?? 0) >= 0 && (limit ?? 100) is >= 1 and <= 100;

    internal static void SetHeaders(HttpResponse response, bool hasMore, long lastSequence)
    {
        response.Headers["X-Has-More"] = hasMore ? "true" : "false";
        if (hasMore)
            response.Headers["X-Next-After-Sequence"] = lastSequence.ToString(CultureInfo.InvariantCulture);
    }
}
