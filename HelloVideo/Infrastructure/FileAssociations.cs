using System.Diagnostics;
using System.Reflection;
using HelloVideo.Models;

namespace HelloVideo.Infrastructure;

internal sealed record AssociationState(bool Registered, bool IsDefault);
internal sealed record AssociationResult(string Message);
internal interface IFileAssociationBackend
{
    string Hint { get; }
    AssociationState GetState(FileFormatOption format);
    AssociationResult Associate(IReadOnlyList<FileFormatOption> formats);
    AssociationResult Unassociate(IReadOnlyList<FileFormatOption> formats);
}

internal static class FileAssociations
{
    public static List<FileFormatOption> CreateFormats() =>
    [
        new(".mp4", "video/mp4"), new(".mkv", "video/x-matroska"), new(".avi", "video/x-msvideo"),
        new(".mov", "video/quicktime"), new(".wmv", "video/x-ms-wmv"), new(".webm", "video/webm"),
        new(".flv", "video/x-flv"), new(".m4v", "video/x-m4v"), new(".mpg", "video/mpeg"),
        new(".mpeg", "video/mpeg"), new(".ts", "video/mp2t"), new(".m2ts", "video/mp2t"),
        new(".mts", "video/mp2t"), new(".3gp", "video/3gpp"), new(".3g2", "video/3gpp2"),
        new(".vob", "video/mpeg"), new(".ogv", "video/ogg"), new(".ogm", "video/ogg"),
        new(".rmvb", "application/vnd.rn-realmedia-vbr"), new(".rm", "application/vnd.rn-realmedia"),
        new(".asf", "video/x-ms-asf"), new(".divx", "video/x-msvideo")
    ];

    public static IFileAssociationBackend CreateBackend()
    {
        if (OperatingSystem.IsWindows()) return new WindowsFileAssociations();
        if (OperatingSystem.IsMacOS()) return new MacFileAssociations();
        if (OperatingSystem.IsLinux()) return new LinuxFileAssociations();
        throw new PlatformNotSupportedException("当前平台不支持文件格式关联。");
    }

    public static string Run(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException($"无法启动 {executable}。");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(5000))
        {
            process.Kill(entireProcessTree: true);
            throw new IOException($"{executable} 未在预期时间内响应。");
        }
        if (process.ExitCode != 0) throw new IOException($"{executable} 执行失败：{error.GetAwaiter().GetResult().Trim()}");
        return output.GetAwaiter().GetResult().Trim();
    }
}

internal sealed record AppLaunchCommand(string Executable, IReadOnlyList<string> Arguments)
{
    public static AppLaunchCommand Current()
    {
        var host = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "HelloVideo.exe" : "HelloVideo");
        if (File.Exists(host)) return new(host, []);
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
            return new(Environment.ProcessPath!, [typeof(App).Assembly.Location]);
        throw new IOException("请从 HelloVideo 的完整发布目录启动后，再设置文件关联。");
    }

    public string WindowsOpenCommand => string.Join(" ", new[] { Executable }.Concat(Arguments).Select(WindowsQuote)) + " \"%1\"";
    public string DesktopExec => string.Join(" ", new[] { Executable }.Concat(Arguments).Select(DesktopQuote)) + " %F";
    private static string WindowsQuote(string value)
    {
        if (value.IndexOfAny(['\0', '\r', '\n', '"']) >= 0) throw new IOException("应用路径包含不支持的字符。");
        return "\"" + value + "\"";
    }
    internal static string DesktopQuote(string value)
    {
        if (value.IndexOfAny(['\0', '\r', '\n', '=']) >= 0) throw new IOException("应用路径包含不支持的字符。");
        return "\"" + value.Replace("\\", "\\\\\\\\").Replace("\"", "\\\\\"")
            .Replace("`", "\\\\`").Replace("$", "\\\\$").Replace("%", "%%") + "\"";
    }
}
