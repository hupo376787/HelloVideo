using System.Runtime.InteropServices;
using System.Text;
using HelloVideo.Models;

namespace HelloVideo.Infrastructure;

internal sealed class MacFileAssociations : IFileAssociationBackend
{
    internal const string BundleId = "com.hellovideo.player";
    private readonly AssociationBackup _backup = new("mac");
    public string Hint => "请从 HelloVideo.app 启动。关联后记录原默认播放器，取消时恢复；系统要求确认时请在系统提示中选择。原默认未知时，可在 Finder 的“显示简介 → 打开方式”中改用其他播放器。";
    public AssociationState GetState(FileFormatOption format)
    {
        var uti = Uti(format.Extension);
        return new(_backup.Load().ContainsKey(uti), DefaultHandler(uti) == BundleId);
    }
    public AssociationResult Associate(IReadOnlyList<FileFormatOption> formats)
    {
        var bundle = new DirectoryInfo(AppContext.BaseDirectory);
        while (bundle is not null && !bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) bundle = bundle.Parent;
        if (bundle is null) throw new IOException("请使用发布脚本生成 HelloVideo.app，并从该应用包启动后再关联文件。");
        var bytes = Encoding.UTF8.GetBytes(bundle.FullName);
        var url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, bytes, bytes.Length, true);
        try { Check(LSRegisterURL(url, true)); } finally { CFRelease(url); }
        var previous = _backup.Load();
        foreach (var uti in formats.Select(f => Uti(f.Extension)).Distinct())
        {
            if (!previous.ContainsKey(uti))
            {
                var current = DefaultHandler(uti);
                previous[uti] = current == BundleId ? null : current;
                _backup.Save(previous);
            }
            SetDefault(uti, BundleId);
            if (DefaultHandler(uti) != BundleId) throw new IOException("macOS 尚未接受默认播放器设置，请完成系统确认后重新打开设置。");
        }
        return new("常见媒体格式已关联到 HelloVideo。");
    }
    public AssociationResult Unassociate(IReadOnlyList<FileFormatOption> formats)
    {
        var previous = _backup.Load();
        var blocked = 0;
        foreach (var uti in formats.Select(f => Uti(f.Extension)).Distinct())
        {
            if (DefaultHandler(uti) == BundleId)
            {
                if (!previous.TryGetValue(uti, out var prior) || string.IsNullOrEmpty(prior) || prior == BundleId) { blocked++; continue; }
                SetDefault(uti, prior);
                if (DefaultHandler(uti) == BundleId) { blocked++; continue; }
            }
            previous.Remove(uti);
            _backup.Save(previous);
        }
        return new(blocked == 0 ? "已取消常见媒体格式的默认关联，并恢复原播放器。" :
            $"有 {blocked} 种类型无法确定原默认播放器。请在 Finder“显示简介 → 打开方式”中改用其他播放器，再重新打开设置。");
    }
    private static string Uti(string extension)
    {
        var tagClass = String("public.filename-extension"); var tag = String(extension.TrimStart('.'));
        try
        {
            var uti = UTTypeCreatePreferredIdentifierForTag(tagClass, tag, IntPtr.Zero);
            if (uti == IntPtr.Zero) throw new IOException("系统无法识别该文件类型。");
            try { return Read(uti); } finally { CFRelease(uti); }
        }
        finally { CFRelease(tagClass); CFRelease(tag); }
    }
    private static string? DefaultHandler(string uti)
    {
        var type = String(uti);
        try
        {
            var handler = LSCopyDefaultRoleHandlerForContentType(type, 2);
            if (handler == IntPtr.Zero) return null;
            try { return Read(handler); } finally { CFRelease(handler); }
        }
        finally { CFRelease(type); }
    }
    private static void SetDefault(string uti, string bundleId)
    {
        var type = String(uti); var bundle = String(bundleId);
        try { Check(LSSetDefaultRoleHandlerForContentType(type, 2, bundle)); }
        finally { CFRelease(type); CFRelease(bundle); }
    }
    private static void Check(int status) { if (status != 0) throw new IOException($"macOS 文件关联操作未完成（{status}），请检查应用包或系统确认。"); }
    private static IntPtr String(string text) => CFStringCreateWithCString(IntPtr.Zero, text, 0x08000100);
    private static string Read(IntPtr value)
    {
        var buffer = new byte[checked((int)CFStringGetLength(value) * 4 + 1)];
        if (!CFStringGetCString(value, buffer, buffer.Length, 0x08000100)) throw new IOException("无法读取系统文件关联信息。");
        return Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0));
    }
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string LS = "/System/Library/Frameworks/CoreServices.framework/CoreServices";
    [DllImport(CF)] private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);
    [DllImport(CF)] private static extern nint CFStringGetLength(IntPtr value);
    [DllImport(CF)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CFStringGetCString(IntPtr value, [Out] byte[] buffer, nint length, uint encoding);
    [DllImport(CF)] private static extern void CFRelease(IntPtr value);
    [DllImport(CF)] private static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte[] bytes, nint length, [MarshalAs(UnmanagedType.I1)] bool directory);
    [DllImport(LS)] private static extern IntPtr UTTypeCreatePreferredIdentifierForTag(IntPtr tagClass, IntPtr tag, IntPtr conformsTo);
    [DllImport(LS)] private static extern IntPtr LSCopyDefaultRoleHandlerForContentType(IntPtr type, uint role);
    [DllImport(LS)] private static extern int LSSetDefaultRoleHandlerForContentType(IntPtr type, uint role, IntPtr bundleId);
    [DllImport(LS)] private static extern int LSRegisterURL(IntPtr url, [MarshalAs(UnmanagedType.I1)] bool update);
}
