using Avalonia.Platform.Storage;

namespace HelloVideo.Infrastructure;

internal static class MediaPath
{
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Contains('\0')) return null;
        if (value.Length > 1 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
        if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsFile) return null;
            value = uri.LocalPath;
        }
        try
        {
            var fullPath = Path.GetFullPath(value);
            return ForPlayback(fullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    public static string ForPlayback(string path)
    {
        if (!OperatingSystem.IsWindows() || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.Length < 260)
            return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    public static string ComparisonKey(string path)
    {
        var fullPath = Normalize(path) ?? path;
        if (!OperatingSystem.IsWindows() || fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)) return fullPath;
        return fullPath.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + fullPath[2..] : @"\\?\" + fullPath;
    }

    public static string? FromStorageItem(IStorageItem item)
    {
        try
        {
            if (item.TryGetLocalPath() is { } path) return Normalize(path);
            // A custom drag source can supply an extended local path as a
            // relative Uri. It is not a file Uri, so TryGetLocalPath returns null.
            return FromUri(item.Path);
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException or IOException or NotSupportedException)
        { return null; }
    }

    internal static string? FromUri(Uri uri) => uri.IsAbsoluteUri
        ? uri.IsFile ? Normalize(uri.LocalPath) : null
        : Path.IsPathFullyQualified(uri.OriginalString) ? Normalize(uri.OriginalString) : null;
}
