using HelloVideo.Models;

namespace HelloVideo.Infrastructure;

internal sealed class LinuxFileAssociations : IFileAssociationBackend
{
    internal const string DesktopId = "com.hellovideo.player.user.desktop";
    private readonly AssociationBackup _backup = new("linux");
    private readonly string _data = XdgDirectory("XDG_DATA_HOME",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"));
    private readonly string _config = XdgDirectory("XDG_CONFIG_HOME",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"));
    private static string XdgDirectory(string name, string fallback) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value && Path.IsPathRooted(value) ? value : fallback;
    private string DesktopPath => Path.Combine(_data, "applications", DesktopId);
    public string Hint => "关联常见媒体格式，并记录原默认播放器；取消时恢复原设置。Linux 中同一媒体类型的扩展名会一起生效，需安装 xdg-utils。";
    public AssociationState GetState(FileFormatOption format)
    {
        var current = FileAssociations.Run("xdg-mime", "query", "default", format.MimeType);
        var registered = File.Exists(DesktopPath) && File.ReadAllLines(DesktopPath).Any(line =>
            line.StartsWith("MimeType=") && line[9..].Split(';').Contains(format.MimeType));
        return new(registered, current == DesktopId);
    }
    public AssociationResult Associate(IReadOnlyList<FileFormatOption> formats)
    {
        EnsureManagedDesktop();
        var previous = _backup.Load();
        foreach (var mime in formats.Select(f => f.MimeType).Distinct())
        {
            var current = FileAssociations.Run("xdg-mime", "query", "default", mime);
            if (!previous.ContainsKey(mime)) previous[mime] = current == DesktopId ? null : current;
            // Save before changing the system default, including on partial failure.
            _backup.Save(previous);
            WriteDesktop(previous.Keys);
            FileAssociations.Run("xdg-mime", "default", DesktopId, mime);
            if (FileAssociations.Run("xdg-mime", "query", "default", mime) != DesktopId)
                throw new IOException($"桌面环境没有接受 {mime} 的默认播放器设置，请检查系统的文件关联设置。");
        }
        return new("常见媒体格式已关联到 HelloVideo；同一媒体类型的扩展名会一起生效。");
    }
    public AssociationResult Unassociate(IReadOnlyList<FileFormatOption> formats)
    {
        EnsureManagedDesktop();
        var previous = _backup.Load();
        foreach (var mime in formats.Select(f => f.MimeType).Distinct())
        {
            var current = FileAssociations.Run("xdg-mime", "query", "default", mime);
            previous.TryGetValue(mime, out var prior);
            if (current == DesktopId && !string.IsNullOrEmpty(prior))
                FileAssociations.Run("xdg-mime", "default", prior, mime);
            // Remove only this app's entries. Preserve other handlers and sections.
            foreach (var configFile in MimeAppsFiles())
            {
                if (!File.Exists(configFile)) continue;
                var text = RemoveOwnEntries(File.ReadAllText(configFile), mime);
                File.WriteAllText(configFile + ".hellovideo.tmp", text);
                File.Move(configFile + ".hellovideo.tmp", configFile, true);
            }
            var remaining = previous.Keys.Where(key => key != mime).ToArray();
            WriteDesktop(remaining);
            if (FileAssociations.Run("xdg-mime", "query", "default", mime) == DesktopId)
            {
                WriteDesktop(previous.Keys);
                throw new IOException($"{mime} 仍由桌面环境设为 HelloVideo，请先在系统文件关联设置中改用其他播放器。恢复记录已保留。");
            }
            previous.Remove(mime);
            _backup.Save(previous);
        }
        return new("已取消常见媒体格式的关联；原默认播放器可用时已恢复，其他播放器设置保持不变。");
    }
    private IEnumerable<string> MimeAppsFiles()
    {
        foreach (var folder in new[] { _config, Path.Combine(_data, "applications") })
        {
            yield return Path.Combine(folder, "mimeapps.list");
            foreach (var desktop in (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Split(':'))
                if (desktop.Length > 0 && desktop.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'))
                    yield return Path.Combine(folder, desktop.ToLowerInvariant() + "-mimeapps.list");
        }
    }
    private void EnsureManagedDesktop()
    {
        if (File.Exists(DesktopPath) && !File.ReadAllText(DesktopPath).Contains("X-HelloVideo-Managed=true"))
            throw new IOException("应用菜单中已有同名的手工配置，未覆盖该文件。");
    }
    private void WriteDesktop(IEnumerable<string> mimeTypes)
    {
        var types = mimeTypes.Distinct().ToArray();
        EnsureManagedDesktop();
        if (types.Length == 0) { if (File.Exists(DesktopPath)) File.Delete(DesktopPath); UpdateDesktopCache(); return; }
        var command = AppLaunchCommand.Current();
        Directory.CreateDirectory(Path.GetDirectoryName(DesktopPath)!);
        File.WriteAllText(DesktopPath, "[Desktop Entry]\nType=Application\nName=HelloVideo\n" +
            "Exec=" + command.DesktopExec + "\nTerminal=false\nCategories=AudioVideo;Video;\n" +
            "MimeType=" + string.Join(';', types) + ";\nX-HelloVideo-Managed=true\n");
        UpdateDesktopCache();
    }
    private void UpdateDesktopCache()
    {
        // Optional cache updater; xdg-mime itself remains the required tool.
        try { FileAssociations.Run("update-desktop-database", Path.GetDirectoryName(DesktopPath)!); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { }
    }
    internal static string RemoveOwnEntries(string text, string mime)
    {
        var section = "";
        return string.Join('\n', text.Replace("\r\n", "\n").Split('\n').Select(line =>
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('[')) section = trimmed;
            if (section is not ("[Default Applications]" or "[Added Associations]" or "[Removed Associations]")) return line;
            var equals = line.IndexOf('=');
            if (equals < 0 || line[..equals].Trim() != mime) return line;
            var handlers = line[(equals + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries).Where(id => id.Trim() != DesktopId).ToArray();
            return line[..(equals + 1)] + string.Join(';', handlers) + (handlers.Any() ? ";" : "");
        }));
    }
}
