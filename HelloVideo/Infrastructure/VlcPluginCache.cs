using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HelloVideo.Infrastructure;

internal static class VlcPluginCache
{
    private sealed record Stamp(string Plugins, string Cache);
    private const string Marker = "hellovideo-cache.json";
    private static string CachePath(string root) => Path.Combine(root, "plugins", "plugins.dat");
    private static string Fingerprint(string root)
    {
        var files = Directory.EnumerateFiles(root, "*.dll", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        // ZIP timestamps have two-second precision. No absolute paths: a release
        // can be moved to another directory without invalidating its cache.
        var text = string.Join('\n', files.Select(path =>
        {
            var info = new FileInfo(path);
            return Path.GetRelativePath(root, path).Replace('\\', '/') + "|" + info.Length + "|" +
                (new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds() / 2);
        }));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
    internal static bool IsValid(string root)
    {
        try
        {
            var marker = Path.Combine(root, Marker);
            if (!File.Exists(marker) || new FileInfo(marker).Length > 4096 || !File.Exists(CachePath(root))) return false;
            var stamp = JsonSerializer.Deserialize<Stamp>(File.ReadAllText(marker));
            return stamp is not null && stamp.Plugins == Fingerprint(root) &&
                stamp.Cache == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(CachePath(root))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }
    internal static void Seal(string root) => File.WriteAllText(Path.Combine(root, Marker),
        JsonSerializer.Serialize(new Stamp(Fingerprint(root), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(CachePath(root)))))));
}
