namespace PrismBolt.Core.Services;

/// <summary>
/// Positional tab numbering. Numbers are always derived from the current visual order
/// so they can never drift after inserts, closes, or reorders.
/// </summary>
public static class TabNumbering
{
    /// <summary>Returns id → 1-based position for the ordered list.</summary>
    public static Dictionary<T, int> Compute<T>(IReadOnlyList<T> orderedIds)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(orderedIds);

        var map = new Dictionary<T, int>(orderedIds.Count);
        for (var i = 0; i < orderedIds.Count; i++)
        {
            map[orderedIds[i]] = i + 1;
        }

        return map;
    }

    /// <summary>Clamps a remembered close position into the current tab list for reopen.</summary>
    public static int ReinsertIndex(int savedPosition, int currentCount)
    {
        if (currentCount <= 0)
        {
            return 0;
        }

        return Math.Clamp(savedPosition, 0, currentCount);
    }

    /// <summary>0-based index of the tab that should become active after closing <paramref name="closedIndex"/>.</summary>
    public static int? NextActiveIndexAfterClose(int closedIndex, int countAfterClose)
    {
        if (countAfterClose <= 0)
        {
            return null;
        }

        return Math.Clamp(closedIndex, 0, countAfterClose - 1);
    }
}
