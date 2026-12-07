using Avalonia;

namespace HelloVideo.Infrastructure;

internal static class WindowEdgeSnap
{
    // All geometry is in desktop pixels; the attraction distance is DPI scaled.
    internal static PixelPoint Apply(PixelPoint position, PixelSize size, DisplayWorkArea screen)
    {
        var work = screen.Bounds;
        if (work.Width <= 0 || work.Height <= 0 || size.Width <= 0 || size.Height <= 0) return position;
        var distance = 12 * screen.Scale;
        return new PixelPoint(
            SnapAxis(position.X, size.Width, work.X, work.Right, distance),
            SnapAxis(position.Y, size.Height, work.Y, work.Bottom, distance));
    }

    private static int SnapAxis(int position, int size, int start, int end, double distance)
    {
        var near = Math.Abs((long)position - start);
        var far = Math.Abs((long)position + size - end);
        if (near <= distance && near <= far) return start;
        if (far <= distance) return end - size;
        return position;
    }
}
