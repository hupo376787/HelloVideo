using System.Runtime.InteropServices;
using System.Text;

namespace HelloVideo.Infrastructure;

internal static class WindowsShellDrop
{
    // Explorer supplies CIDA alongside CF_HDROP. Resolve its original UTF-16
    // paths when Avalonia's storage-item conversion has filtered out a file.
    public static string[] ReadPaths(byte[] data)
    {
        if (!OperatingSystem.IsWindows() || data.Length < 8 || data.Length > 16 * 1024 * 1024) return [];
        var count = BitConverter.ToUInt32(data, 0);
        if (count == 0 || count > 4096 || (ulong)(count + 2) * 4 > (ulong)data.Length) return [];
        var headerSize = checked((int)(count + 2) * 4);
        var offsets = new int[count + 1];
        for (var i = 0; i < offsets.Length; i++)
        {
            var offset = BitConverter.ToUInt32(data, 4 + i * 4);
            if (offset < headerSize || offset > data.Length - 2) return [];
            offsets[i] = (int)offset;
            if (!ValidPidl(data, (int)offset)) return [];
        }
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        var paths = new List<string>();
        try
        {
            var parent = pin.AddrOfPinnedObject() + offsets[0];
            for (var i = 1; i < offsets.Length; i++)
            {
                var absolute = ILCombine(parent, pin.AddrOfPinnedObject() + offsets[i]);
                if (absolute == IntPtr.Zero) continue;
                try
                {
                    var buffer = new StringBuilder(32768);
                    if (SHGetPathFromIDListEx(absolute, buffer, (uint)buffer.Capacity, 0)) paths.Add(buffer.ToString());
                }
                finally { ILFree(absolute); }
            }
        }
        finally { pin.Free(); }
        return paths.ToArray();
    }

    private static bool ValidPidl(byte[] data, int offset)
    {
        while (offset <= data.Length - 2)
        {
            var length = BitConverter.ToUInt16(data, offset);
            if (length == 0) return true;
            if (length < 2 || length > data.Length - offset) return false;
            offset += length;
        }
        return false;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern IntPtr ILCombine(IntPtr parent, IntPtr child);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void ILFree(IntPtr item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListEx(IntPtr item, StringBuilder path, uint length, uint flags);
}
