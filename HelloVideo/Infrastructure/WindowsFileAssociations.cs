using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using HelloVideo.Models;

namespace HelloVideo.Infrastructure;

[SupportedOSPlatform("windows")]
internal sealed class WindowsFileAssociations(RegistryKey? userRoot = null, AppLaunchCommand? command = null,
    bool notifyShell = true) : IFileAssociationBackend
{
    private const string Capabilities = @"Software\HelloVideo\Capabilities";
    private readonly bool _customRoot = userRoot is not null;
    private readonly RegistryKey _root = userRoot ?? Registry.CurrentUser;
    public string Hint => "打开时注册常见媒体格式，关闭时取消注册。默认播放器可在 Windows 系统设置中选择。";
    internal static string ProgId(string extension) => "HelloVideo" + extension;
    public AssociationState GetState(FileFormatOption format)
    {
        var id = ProgId(format.Extension);
        using var app = _root.OpenSubKey(@"Software\Classes\" + id);
        using var map = _root.OpenSubKey(Capabilities + @"\FileAssociations");
        return new(app?.GetValue("HelloVideoOwned") as string == "1" && map?.GetValue(format.Extension) as string == id,
            string.Equals(DefaultProgId(format.Extension), id, StringComparison.OrdinalIgnoreCase));
    }
    private string? DefaultProgId(string extension)
    {
        using var choice = _root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + extension + @"\UserChoice");
        if (choice?.GetValue("ProgId") is string chosen) return chosen;
        using var perUser = _root.OpenSubKey(@"Software\Classes\" + extension);
        if (perUser?.GetValue(null) is string local) return local;
        if (_customRoot) return null;
        using var global = Registry.ClassesRoot.OpenSubKey(extension);
        return global?.GetValue(null) as string;
    }
    public AssociationResult Associate(IReadOnlyList<FileFormatOption> formats)
    {
        var launch = command ?? AppLaunchCommand.Current();
        foreach (var format in formats)
        {
            var id = ProgId(format.Extension);
            using var existing = _root.OpenSubKey(@"Software\Classes\" + id);
            if (existing is not null && existing.GetValue("HelloVideoOwned") as string != "1")
                throw new IOException($"{format.Extension} 的 HelloVideo 注册项与其他配置冲突，未覆盖该项。");
            using var type = _root.CreateSubKey(@"Software\Classes\" + id);
            type.SetValue(null, $"HelloVideo {format.Label} 视频");
            type.SetValue("HelloVideoOwned", "1");
            using (var icon = type.CreateSubKey("DefaultIcon"))
                icon.SetValue(null, "\"" + Path.Combine(AppContext.BaseDirectory, "Assets", "HelloVideo.ico") + "\",0");
            using (var open = type.CreateSubKey(@"shell\open\command")) open.SetValue(null, launch.WindowsOpenCommand);
            using (var with = _root.CreateSubKey(@"Software\Classes\" + format.Extension + @"\OpenWithProgids"))
                with.SetValue(id, Array.Empty<byte>(), RegistryValueKind.None);
            using var map = _root.CreateSubKey(Capabilities + @"\FileAssociations");
            map.SetValue(format.Extension, id);
        }
        using (var caps = _root.CreateSubKey(Capabilities))
        {
            caps.SetValue("ApplicationName", "HelloVideo");
            caps.SetValue("ApplicationDescription", "HelloVideo 跨平台视频播放器");
        }
        using (var apps = _root.CreateSubKey(@"Software\RegisteredApplications")) apps.SetValue("HelloVideo", Capabilities);
        Notify();
        return new("已注册常见媒体格式，可在 Windows 系统设置中选择默认播放器。");
    }
    public AssociationResult Unassociate(IReadOnlyList<FileFormatOption> formats)
    {
        var retainedDefaults = 0;
        foreach (var format in formats)
        {
            var isDefault = GetState(format).IsDefault;
            var id = ProgId(format.Extension);
            using (var with = _root.OpenSubKey(@"Software\Classes\" + format.Extension + @"\OpenWithProgids", writable: true))
                with?.DeleteValue(id, throwOnMissingValue: false);
            using (var map = _root.OpenSubKey(Capabilities + @"\FileAssociations", writable: true))
                if (map?.GetValue(format.Extension) as string == id) map.DeleteValue(format.Extension, false);
            bool owned;
            using (var type = _root.OpenSubKey(@"Software\Classes\" + id)) owned = type?.GetValue("HelloVideoOwned") as string == "1";
            // UserChoice is protected by Windows. Remove our advertised
            // registration but retain a working command while still selected as
            // default, avoiding a dangling system handler after switching off.
            if (owned && isDefault) retainedDefaults++;
            else if (owned) { _root.DeleteSubKeyTree(@"Software\Classes\" + id, false); }
        }
        using (var map = _root.OpenSubKey(Capabilities + @"\FileAssociations"))
        {
            if (map?.ValueCount == 0)
            {
                using var apps = _root.OpenSubKey(@"Software\RegisteredApplications", writable: true);
                if (apps?.GetValue("HelloVideo") as string == Capabilities) apps.DeleteValue("HelloVideo", false);
                // Keep the otherwise empty private capabilities key; never remove other registry data.
            }
        }
        Notify();
        return retainedDefaults > 0
            ? new("已取消文件关联注册。系统仍选用 HelloVideo 的文件类型可在 Windows 设置中改用其他播放器。")
            : new("已取消文件关联注册。");
    }
    private void Notify() { if (notifyShell) SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); }
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
