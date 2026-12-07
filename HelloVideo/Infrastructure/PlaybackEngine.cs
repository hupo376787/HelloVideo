using LibVLCSharp.Shared;

namespace HelloVideo.Infrastructure;

// Construct and dispose on a worker; native library/plugin discovery can take seconds.
internal sealed class PlaybackEngine : IDisposable
{
    private static readonly Lazy<Task<PlaybackEngine>> Warm = new(() => Task.Run(() => new PlaybackEngine()));
    public static Task<PlaybackEngine> WarmUp() => Warm.Value;
    public LibVLC Vlc { get; }
    public MediaPlayer Player { get; }

    public PlaybackEngine(params string[] additionalOptions)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var nativeRoot = OperatingSystem.IsWindows() ? Path.Combine(AppContext.BaseDirectory, "libvlc",
            "win-" + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()) : null;
        var cached = nativeRoot is not null && VlcPluginCache.IsValid(nativeRoot);
        Core.Initialize(nativeRoot);
        System.Diagnostics.Trace.WriteLine($"HelloVideo startup: native library {clock.ElapsedMilliseconds} ms; plugin cache={cached}.");
        // Keep platform/GPU selection automatic; don't force a Windows-only decoder.
        // Fast seek favors the nearest keyframe instead of decoding an entire GOP.
        string[] options = ["--no-video-title-show", "--no-snapshot-preview",
            "--input-fast-seek", "--avcodec-hw=any", "--quiet", .. (cached ? new[] { "--no-plugins-scan" } : Array.Empty<string>()), .. additionalOptions];
        Vlc = new LibVLC(options);
        System.Diagnostics.Trace.WriteLine($"HelloVideo startup: LibVLC ready {clock.ElapsedMilliseconds} ms.");
        try
        {
            Player = new MediaPlayer(Vlc) { FileCaching = 150 };
            System.Diagnostics.Trace.WriteLine($"HelloVideo startup: media player ready {clock.ElapsedMilliseconds} ms.");
        }
        catch
        {
            Vlc.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        try
        {
            try { Player.Stop(); }
            finally { Player.Dispose(); }
        }
        finally { Vlc.Dispose(); }
    }
}
