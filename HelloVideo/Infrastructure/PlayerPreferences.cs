using System.Text.Json;

namespace HelloVideo.Infrastructure;

internal sealed class PlayerPreferences
{
    private readonly string _path;
    private readonly SemaphoreSlim _writeLock = new(1);
    private int _revision;
    internal string FilePath => _path;
    public PlayerPreferences(string? path = null) => _path = path ??
        Environment.GetEnvironmentVariable("HELLOVIDEO_PREFERENCES_PATH") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HelloVideo", "settings.json");

    public PlayerSettings Load()
    {
        try
        {
            if (!File.Exists(_path) || new FileInfo(_path).Length > 4096) return new();
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var settings = JsonSerializer.Deserialize<PlayerSettings>(stream) ?? new();
            return settings.Normalize();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public Task SaveAsync(PlayerSettings settings) => SaveCoreAsync(settings, false);
    public Task<bool> SaveForWindowAsync(PlayerSettings settings, bool updateInstancePolicy) => SaveCoreAsync(settings, !updateInstancePolicy);

    private async Task<bool> SaveCoreAsync(PlayerSettings settings, bool preserveInstancePolicy)
    {
        var revision = Interlocked.Increment(ref _revision);
        await _writeLock.WaitAsync();
        try
        {
            if (revision != _revision) return false;
            using var lease = await ProcessFileLock.AcquireAsync(_path + ".lock").ConfigureAwait(false);
            if (revision != _revision) return false;
            if (preserveInstancePolicy) settings = settings with { AllowMultipleInstances = Load().AllowMultipleInstances };
            var pending = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(settings.Normalize())).ConfigureAwait(false);
                File.Move(pending, _path, overwrite: true);
                return true;
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.WriteLine($"HelloVideo settings: {e.Message}"); return false; }
        finally { _writeLock.Release(); }
    }
}

internal sealed record PlayerSettings(bool CompactControls = false, bool FrostedBackground = true,
    int ThemeMode = 0, bool FillWindow = false, double Volume = 80, double LastAudibleVolume = 80, WindowPlacement? WindowPlacement = null, bool RememberPlaybackProgress = true, bool AllowMultipleInstances = false)
{
    public PlayerSettings Normalize()
    {
        var volume = double.IsFinite(Volume) ? Math.Clamp(Volume, 0, 100) : 80;
        var audible = volume > 0 ? volume : double.IsFinite(LastAudibleVolume) && LastAudibleVolume > 0
            ? Math.Min(LastAudibleVolume, 100) : 80;
        return this with { ThemeMode = ThemeMode is >= 0 and <= 2 ? ThemeMode : 0, Volume = volume, LastAudibleVolume = audible, WindowPlacement = WindowPlacement?.Normalize() };
    }
}
