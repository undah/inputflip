namespace InputFlip.Core.Monitors;

/// <summary>
/// How big the app window is and where it goes. It's as tall as its content until you drag its top or bottom edge;
/// from then on it keeps your height and scrolls. It grows upwards when there's no room left below.
/// </summary>
public static class WindowFit
{
    /// <summary>Dragging the edge to within this many DIPs of the content's height means "fit the content again".</summary>
    public const double SnapDip = 16;

    /// <param name="chosen">The height you dragged it to, or null to follow the content.</param>
    /// <param name="content">What the content needs.</param>
    public static double Height(double? chosen, double content, double min, double max) =>
        Math.Clamp(chosen ?? content, min, Math.Max(min, max));

    public static double Width(double? chosen, double min, double max) =>
        Math.Clamp(chosen ?? min, min, Math.Max(min, max));

    /// <summary>What to remember after an edge was let go: null when it's back at the content's height.</summary>
    public static double? ChosenHeight(double dragged, double content) =>
        Math.Abs(dragged - content) <= SnapDip ? null : dragged;

    /// <summary>What to remember after a side was let go: null when it's back at the narrowest.</summary>
    public static double? ChosenWidth(double dragged, double min) =>
        dragged - min <= SnapDip ? null : dragged;

    /// <summary>
    /// Top-left corner for a window of this size. It stays where you put it (<paramref name="home"/>). Only what it has
    /// grown since then moves it, up or to the left, so the part that appeared stays on the screen; when it shrinks
    /// again it goes back. A window you left partly off the screen stays that way, unless <paramref name="allOfIt"/>.
    /// </summary>
    /// <param name="home">Where you put it, and its size at that moment.</param>
    /// <param name="work">The screen without the taskbar.</param>
    /// <param name="allOfIt">Something was opened that has to be seen (the brightness panel): the whole height on the screen.</param>
    public static (int X, int Y) Place(ScreenRect home, int width, int height, ScreenRect work, bool allOfIt = false) =>
        (Shift(home.Left, width - (home.Right - home.Left), width, work.Left, work.Right),
         Shift(home.Top, allOfIt ? int.MaxValue : height - (home.Bottom - home.Top), height, work.Top, work.Bottom));

    private static int Shift(int start, int grown, int length, int workStart, int workEnd)
    {
        int over = start + length - workEnd;
        if (over <= 0 || grown <= 0) return start;
        int moved = start - Math.Min(over, grown);
        return Math.Max(moved, Math.Min(start, workStart));
    }

    /// <summary>Top-left corner that puts the whole window on the screen, for when it opens.</summary>
    public static (int X, int Y) Inside(int x, int y, int width, int height, ScreenRect work) =>
        (Math.Max(work.Left, Math.Min(x, work.Right - width)), Math.Max(work.Top, Math.Min(y, work.Bottom - height)));
}
