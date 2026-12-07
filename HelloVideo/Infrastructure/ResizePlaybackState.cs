namespace HelloVideo.Infrastructure;

// Records user intent separately from VLC's asynchronously updated IsPlaying state.
public sealed class ResizePlaybackState
{
    public bool IsResizing { get; private set; }
    public bool WantsPlayback { get; private set; }

    public void SetPlayback(bool playing) => WantsPlayback = playing;

    public bool BeginResize()
    {
        if (IsResizing) return false;
        IsResizing = true;
        return WantsPlayback;
    }

    public bool EndResize()
    {
        if (!IsResizing) return false;
        IsResizing = false;
        return WantsPlayback;
    }

    public void Reset()
    {
        WantsPlayback = false;
        IsResizing = false;
    }
}
