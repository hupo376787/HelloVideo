using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace HelloVideo.Infrastructure;

internal static class NativePanelCorners
{
    // Clip the native blur as well as the XAML border. A rounded XAML border
    // alone leaves square patches of OS blur outside its corners on Windows.
    public static void Apply(Window window, double radius)
    {
        if (!OperatingSystem.IsWindows()) return;
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero || !double.IsFinite(window.Width) || !double.IsFinite(window.Height)) return;
        // Width/Height are the requested client size. The OS rectangle can still
        // contain the initial small size until the queued resize is committed.
        var width = (int)Math.Ceiling(window.Width * window.RenderScaling);
        var height = (int)Math.Ceiling(window.Height * window.RenderScaling);
        var diameter = (int)Math.Ceiling(radius * 2 * window.RenderScaling);
        var region = CreateRoundRectRgn(0, 0, width + 1, height + 1, diameter, diameter);
        if (region == IntPtr.Zero) return;
        // On success, ownership of the region transfers to the OS.
        if (SetWindowRgn(handle, region, true) == 0) DeleteObject(region);
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr window, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr value);
}
