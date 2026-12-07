using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace HelloVideo.Infrastructure;

internal static class NativeWindowOrder
{
    // Layers are ordered back to front; promoting only the owner hides VLC's
    // independent video/input overlay behind the main window.
    public static void Synchronize(Window owner, IEnumerable<Window?> layers)
    {
        if (!OperatingSystem.IsWindows() || !owner.IsVisible || owner.WindowState == WindowState.Minimized) return;
        var ordered = new[] { owner }.Concat(layers).OfType<Window>().Distinct().Where(window => window.IsVisible).ToArray();
        foreach (var window in ordered)
        {
            var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) continue;
            // Reapply the complete stack, settings last, without changing
            // positions, sizes or focus. Never activate windows to fix order.
            SetWindowPos(handle, new IntPtr(owner.Topmost ? -1 : -2), 0, 0, 0, 0, 0x0213);
            // HWND_NOTOPMOST does not raise a window already in the normal
            // band. Explicitly order it within that band as well.
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x0213);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
