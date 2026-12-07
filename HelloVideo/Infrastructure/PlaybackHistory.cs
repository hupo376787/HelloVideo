using System.Text.Json;

namespace HelloVideo.Infrastructure;

internal sealed record MediaFileStamp(long Length, long LastWriteUtcTicks);
internal sealed record PlaybackStart(MediaFileStamp? Stamp, long PositionMs);
internal sealed record PlaybackBookmark(string Path, long PositionMs, long DurationMs, MediaFileStamp Stamp, DateTime UpdatedUtc);

internal sealed class PlaybackHistory
{
    private const int Limit = 500;
    private readonly string _path;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeLock = new(1);
    private readonly Dictionary<string, PlaybackBookmark> _entries = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Dictionary<string, PlaybackBookmark> _dirty = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private bool _loaded;
    private int _revision;

    public PlaybackHistory(string? path = null)
    {
        var preferences = Environment.GetEnvironmentVariable("HELLOVIDEO_PREFERENCES_PATH");
        _path = path ?? (preferences is not null ? preferences + ".history.json" : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HelloVideo", "playback-history.json"));
    }
    // Called on a worker when opening a local file; no directory scans at startup.
    public PlaybackStart Open(string path)
    {
        try
        {
            var fullPath = System.IO.Path.GetFullPath(path);
            var info = new FileInfo(fullPath);
            if (!info.Exists) return new(null, 0);
            var stamp = new MediaFileStamp(info.Length, info.LastWriteTimeUtc.Ticks);
            lock (_gate)
            {
                Load(refresh: true);
                return new(stamp, _entries.TryGetValue(MediaPath.ComparisonKey(fullPath), out var bookmark) && bookmark.Stamp == stamp
                    ? bookmark.PositionMs : 0);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return new(null, 0); }
    }
    private Dictionary<string, PlaybackBookmark> ReadEntries()
    {
        var result = new Dictionary<string, PlaybackBookmark>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        try
        {
            if (!File.Exists(_path) || new FileInfo(_path).Length > 1_048_576) return result;
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var saved = JsonSerializer.Deserialize<PlaybackBookmark[]>(stream) ?? [];
            foreach (var bookmark in saved.Where(b => b is not null && !string.IsNullOrWhiteSpace(b.Path) &&
                b.Stamp is not null && b.PositionMs >= 0 && b.DurationMs > b.PositionMs && b.Stamp.Length >= 0)
                .OrderByDescending(b => b.UpdatedUtc).Take(Limit))
                result.TryAdd(MediaPath.ComparisonKey(bookmark.Path), bookmark);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        return result;
    }

    private void Load(bool refresh = false)
    {
        if (_loaded && !refresh) return;
        _loaded = true;
        _entries.Clear();
        foreach (var entry in ReadEntries()) _entries[entry.Key] = entry.Value;
        foreach (var entry in _dirty) _entries[entry.Key] = entry.Value;
    }
    public Task RecordAsync(string path, MediaFileStamp stamp, long positionMs, long durationMs)
    {
        PlaybackBookmark[] snapshot;
        int revision;
        lock (_gate)
        {
            Load();
            var fullPath = System.IO.Path.GetFullPath(path);
            var key = MediaPath.ComparisonKey(fullPath);
            if (durationMs <= 0) return Task.CompletedTask;
            if (positionMs <= 0 || positionMs >= durationMs - Math.Min(1000, durationMs / 20)) positionMs = 0;
            // Zero-position records also carry a timestamp so an older writer
            // cannot resurrect a position cleared by another playing window.
            _entries[key] = _dirty[key] = new(fullPath, positionMs, durationMs, stamp, DateTime.UtcNow);
            snapshot = _dirty.Values.ToArray();
            if (_entries.Count > Limit)
            {
                var newest = _entries.Values.OrderByDescending(bookmark => bookmark.UpdatedUtc).Take(Limit).ToArray();
                _entries.Clear();
                foreach (var bookmark in newest) _entries.Add(MediaPath.ComparisonKey(bookmark.Path), bookmark);
            }
            revision = ++_revision;
        }
        return WriteAsync(snapshot, revision);
    }
    private async Task WriteAsync(PlaybackBookmark[] snapshot, int revision)
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (revision != Volatile.Read(ref _revision)) return;
            using var lease = await ProcessFileLock.AcquireAsync(_path + ".lock").ConfigureAwait(false);
            var merged = ReadEntries();
            foreach (var bookmark in snapshot)
            {
                var key = MediaPath.ComparisonKey(bookmark.Path);
                if (!merged.TryGetValue(key, out var current) || current.UpdatedUtc <= bookmark.UpdatedUtc) merged[key] = bookmark;
            }
            var saved = merged.Values.OrderByDescending(bookmark => bookmark.UpdatedUtc).Take(Limit).ToArray();
            var pending = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(saved)).ConfigureAwait(false);
                File.Move(pending, _path, true);
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
            lock (_gate)
            {
                foreach (var bookmark in snapshot)
                {
                    var key = MediaPath.ComparisonKey(bookmark.Path);
                    if (_dirty.TryGetValue(key, out var current) && ReferenceEquals(current, bookmark)) _dirty.Remove(key);
                }
                _entries.Clear();
                foreach (var bookmark in saved) _entries[MediaPath.ComparisonKey(bookmark.Path)] = bookmark;
                foreach (var entry in _dirty) _entries[entry.Key] = entry.Value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.WriteLine($"HelloVideo playback history: {ex.Message}"); }
        finally { _writeLock.Release(); }
    }
}
