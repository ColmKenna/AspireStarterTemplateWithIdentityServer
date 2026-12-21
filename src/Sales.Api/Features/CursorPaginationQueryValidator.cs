using System.Globalization;

namespace Sales.Api.Features;

internal static class CursorPaginationQueryValidator
{
    public const string NextCursorHeaderName = "X-Next-Cursor";

    public static Dictionary<string, string[]>? Validate(
        string? limit,
        string? cursor,
        int defaultLimit,
        int maxLimit,
        Func<string, bool> isValidCursor,
        out int effectiveLimit)
    {
        Dictionary<string, string[]>? validationErrors = null;
        effectiveLimit = defaultLimit;

        if (limit is not null &&
            (!int.TryParse(limit, NumberStyles.Integer, CultureInfo.InvariantCulture, out effectiveLimit) ||
             effectiveLimit < 1 ||
             effectiveLimit > maxLimit))
        {
            validationErrors ??= new Dictionary<string, string[]>();
            validationErrors["limit"] = [$"Limit must be an integer between 1 and {maxLimit}."];
        }

        if (cursor is not null && !isValidCursor(cursor))
        {
            validationErrors ??= new Dictionary<string, string[]>();
            validationErrors["cursor"] = ["Cursor is invalid."];
        }

        return validationErrors;
    }
}
