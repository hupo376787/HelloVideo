using Avalonia;

namespace HelloVideo.Infrastructure;

// Size is in logical units; desktop position and working areas are in pixels.
internal sealed record WindowPlacement(double Width, double Height, int X, int Y, bool Maximized = false)
{
    public WindowPlacement? Normalize() => double.IsFinite(Width) && double.IsFinite(Height) &&
        Width > 0 && Height > 0 && Width <= 100_000 && Height <= 100_000
        ? this with { Width = Math.Max(300, Width), Height = Math.Max(200, Height) } : null;

    public WindowPlacement FitToScreens(IReadOnlyList<DisplayWorkArea> screens)
    {
        screens = screens.Where(screen => screen.Bounds.Width > 0 && screen.Bounds.Height > 0).ToArray();
        if (screens.Count == 0) return this;
        var selected = screens.FirstOrDefault(screen => screen.IsPrimary) ?? screens[0];
        double bestOverlap = 0;
        foreach (var screen in screens)
        {
            var rect = new PixelRect(X, Y, (int)Math.Ceiling(Width * screen.Scale), (int)Math.Ceiling(Height * screen.Scale));
            var overlap = rect.Intersect(screen.Bounds);
            var area = (double)overlap.Width * overlap.Height;
            if (area <= bestOverlap) continue;
            bestOverlap = area;
            selected = screen;
        }
        var work = selected.Bounds;
        var width = Math.Max(300, Math.Min(Width, work.Width / selected.Scale));
        var height = Math.Max(200, Math.Min(Height, work.Height / selected.Scale));
        var pixelWidth = (int)Math.Ceiling(width * selected.Scale);
        var pixelHeight = (int)Math.Ceiling(height * selected.Scale);
        var right = work.X + Math.Max(0, work.Width - pixelWidth);
        var bottom = work.Y + Math.Max(0, work.Height - pixelHeight);
        return this with
        {
            Width = width, Height = height,
            X = bestOverlap > 0 ? Math.Clamp(X, work.X, right) : work.X + Math.Max(0, (work.Width - pixelWidth) / 2),
            Y = bestOverlap > 0 ? Math.Clamp(Y, work.Y, bottom) : work.Y + Math.Max(0, (work.Height - pixelHeight) / 2)
        };
    }
}

internal sealed record DisplayWorkArea(PixelRect Bounds, double Scaling, bool IsPrimary = false)
{
    public double Scale => double.IsFinite(Scaling) && Scaling > 0 ? Scaling : 1;
}
