using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace HelloVideo.Infrastructure;

internal static class WindowResizeEdges
{
    private static readonly Cursor Horizontal = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor Vertical = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor NorthWestSouthEast = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor NorthEastSouthWest = new(StandardCursorType.TopRightCorner);

    // Logical units keep the hit targets consistent at different display scales.
    public static WindowEdge? HitTest(Point point, Size size)
    {
        const double edge = 6, corner = 16;
        if (point.X < 0 || point.Y < 0 || point.X > size.Width || point.Y > size.Height) return null;
        var left = point.X <= corner;
        var right = point.X >= size.Width - corner;
        var top = point.Y <= corner;
        var bottom = point.Y >= size.Height - corner;
        if (top && left) return WindowEdge.NorthWest;
        if (top && right) return WindowEdge.NorthEast;
        if (bottom && left) return WindowEdge.SouthWest;
        if (bottom && right) return WindowEdge.SouthEast;
        if (point.X <= edge) return WindowEdge.West;
        if (point.X >= size.Width - edge) return WindowEdge.East;
        if (point.Y <= edge) return WindowEdge.North;
        if (point.Y >= size.Height - edge) return WindowEdge.South;
        return null;
    }

    public static Cursor CursorFor(WindowEdge? edge) => edge switch
    {
        WindowEdge.West or WindowEdge.East => Horizontal,
        WindowEdge.North or WindowEdge.South => Vertical,
        WindowEdge.NorthWest or WindowEdge.SouthEast => NorthWestSouthEast,
        WindowEdge.NorthEast or WindowEdge.SouthWest => NorthEastSouthWest,
        _ => Cursor.Default
    };
}
