using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using System.Runtime.InteropServices;
using System.Text;

namespace HelloVideo.Infrastructure;

internal static class FileDropTarget
{
    internal static readonly DataFormat<byte[]> ShellIdList = DataFormat.CreateBytesPlatformFormat("Shell IDList Array");
    internal static readonly DataFormat<byte[]> FileNameWide = DataFormat.CreateBytesPlatformFormat("FileNameW");
    internal static readonly DataFormat<byte[]> UriList = DataFormat.CreateBytesPlatformFormat("text/uri-list");

    internal static bool CanRead(IDataTransfer data) => data.Contains(DataFormat.File) ||
        data.Contains(ShellIdList) || data.Contains(FileNameWide) || data.Contains(UriList);

    internal static string[] ReadPaths(IDataTransfer data)
    {
        var paths = new List<string>();
        void Add(string? value)
        {
            if (MediaPath.Normalize(value) is { } path && !paths.Any(existing =>
                string.Equals(MediaPath.ComparisonKey(existing), MediaPath.ComparisonKey(path),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) paths.Add(path);
        }
        // Read the unfiltered shell selection first so one rejected long path
        // cannot silently disappear from a mixed, multi-file drop.
        if (OperatingSystem.IsWindows() && ReadBytes(data, ShellIdList) is { } shell)
            foreach (var path in WindowsShellDrop.ReadPaths(shell)) Add(path);
        try
        {
            foreach (var item in data.TryGetFiles() ?? []) Add(MediaPath.FromStorageItem(item));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or COMException) { }
        if (paths.Count == 0 && ReadBytes(data, FileNameWide) is { } wide && wide.Length % 2 == 0)
            foreach (var path in Encoding.Unicode.GetString(wide).Split('\0', StringSplitOptions.RemoveEmptyEntries)) Add(path);
        if (paths.Count == 0 && ReadBytes(data, UriList) is { } uris)
            foreach (var line in Encoding.UTF8.GetString(uris).TrimStart('\uFEFF').Split(['\r', '\n', '\0'], StringSplitOptions.RemoveEmptyEntries))
                if (line.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) Add(line);
        return paths.ToArray();
    }

    private static byte[]? ReadBytes(IDataTransfer data, DataFormat<byte[]> format)
    {
        try { return data.TryGetValue(format) is { Length: <= 16 * 1024 * 1024 } bytes ? bytes : null; }
        catch (Exception ex) when (ex is IOException or ArgumentException or COMException) { return null; }
    }

    public static void Attach(Interactive target, Action<string[]> openFiles, Action wakeControls)
    {
        DragDrop.SetAllowDrop(target, true);
        // DragDrop events are Bubble-only in Avalonia 11. A Tunnel subscription
        // is never invoked, including when the target is VideoView's overlay.
        target.AddHandler(DragDrop.DragEnterEvent, OnDrag, RoutingStrategies.Bubble, handledEventsToo: true);
        target.AddHandler(DragDrop.DragOverEvent, OnDrag, RoutingStrategies.Bubble, handledEventsToo: true);
        target.AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Bubble, handledEventsToo: true);

        void OnDrag(object? sender, DragEventArgs args)
        {
            args.DragEffects = CanRead(args.DataTransfer)
                ? args.DragEffects & DragDropEffects.Copy : DragDropEffects.None;
            args.Handled = true;
            wakeControls();
        }

        void OnDrop(object? sender, DragEventArgs args)
        {
            if (args.Handled) return; // A nested drop target already consumed it.
            args.Handled = true;
            if ((args.DragEffects & DragDropEffects.Copy) == 0) return;
            var paths = ReadPaths(args.DataTransfer);
            if (paths.Length == 0)
            {
                System.Diagnostics.Trace.WriteLine("HelloVideo: dropped data contained no readable local paths; formats=" +
                    string.Join(",", args.DataTransfer.Formats.Select(format => format.Identifier)));
                return;
            }
            args.DragEffects &= DragDropEffects.Copy;
            openFiles(paths);
            wakeControls();
        }
    }
}
