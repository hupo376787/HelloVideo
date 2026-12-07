using LibVLCSharp.Shared;

namespace HelloVideo.Infrastructure;

// Own the callback input for as long as VLC can read it. Dispose only after
// stopping playback, or after Play(newMedia) has replaced the old input.
internal sealed class LocalPlaybackMedia : IDisposable
{
    public Media Media { get; }
    public VLCState State => Media.State;
    private readonly StreamMediaInput? _input;
    private readonly FileStream? _stream;

    public LocalPlaybackMedia(LibVLC vlc, string path)
    {
        if (OperatingSystem.IsWindows() && (path.Length >= 260 || path.StartsWith(@"\\?\", StringComparison.Ordinal)))
        {
            _stream = new FileStream(MediaPath.ForPlayback(path), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.RandomAccess);
            try
            {
                _input = new StreamMediaInput(_stream);
                Media = new Media(vlc, _input);
            }
            catch { _input?.Dispose(); _stream.Dispose(); throw; }
        }
        else Media = new Media(vlc, path, FromType.FromPath);
    }

    public void Dispose()
    {
        try { Media.Dispose(); }
        finally
        {
            try { _input?.Dispose(); }
            finally { _stream?.Dispose(); }
        }
    }
}
