using System.Globalization;
using Metashare.Core.Errors;

namespace Metashare.Server.Features;

/// <summary>Fixed, bounded windows for web lists without a configurable page size.</summary>
internal static class WebList
{
    internal const int Size = 20;

    internal static int Offset(int page, int size = Size)
    {
        if (page < 1 || page > int.MaxValue / size)
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_page", "Choose a valid page.");
        }
        return (page - 1) * size;
    }

    internal static IQueryable<T> Batch<T>(this IOrderedQueryable<T> query, int page) =>
        query.Skip(Offset(page)).Take(Size);

    internal static string Cursor(DateTimeOffset at, string key) =>
        at.UtcTicks.ToString(CultureInfo.InvariantCulture) + ":" + key;

    internal static (DateTimeOffset At, string Key) Parse(string cursor)
    {
        var parts = cursor.Split(':', 2);
        if (parts.Length != 2 || parts[1].Length == 0 ||
            !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks < 0 || ticks > DateTimeOffset.MaxValue.Ticks)
        {
            throw InvalidCursor();
        }
        return (new DateTimeOffset(ticks, TimeSpan.Zero), parts[1]);
    }

    internal static MetashareException InvalidCursor() =>
        new(ErrorKind.BadRequest, "invalid_cursor", "Use the cursor from the preceding batch.");
}
