namespace JoesScanner.Helpers;

// Matches the 28-unit filter controls and the approved four-unit gap.
internal static class FilterRowLayout
{
    public const double RowHeight = 28;
    public const double Pitch = RowHeight + 4;

    public static double Extent(int count) => count == 0 ? RowHeight : (count - 1) * Pitch + RowHeight;

    public static (int First, int End) VisibleRange(int count, double top, double viewportHeight)
    {
        var first = Math.Clamp((int)Math.Floor(top / Pitch) - 1, 0, count);
        var end = Math.Clamp((int)Math.Ceiling((top + viewportHeight) / Pitch) + 1, first, count);
        return (first, end);
    }
}
