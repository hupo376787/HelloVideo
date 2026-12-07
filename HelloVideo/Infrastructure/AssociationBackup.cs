using System.Text.Json;

namespace HelloVideo.Infrastructure;

internal sealed class AssociationBackup(string platform)
{
    private readonly string _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "HelloVideo", $"associations-{platform}.json");
    public Dictionary<string, string?> Load()
    {
        if (!File.Exists(_path)) return new(StringComparer.Ordinal);
        try { return JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(_path)) ?? new(); }
        catch (JsonException e) { throw new IOException("关联恢复记录损坏，请保留该文件并在系统中调整默认播放器。", e); }
    }
    public void Save(Dictionary<string, string?> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(entries));
        File.Move(_path + ".tmp", _path, true);
    }
}
