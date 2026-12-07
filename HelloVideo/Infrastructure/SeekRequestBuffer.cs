namespace HelloVideo.Infrastructure;

// Coalesce pointer motion so 4K decoding is not restarted for every input event.
// All access is on the UI thread; timestamps come from a monotonic clock.
internal sealed class SeekRequestBuffer
{
    private double? _pending;
    private double? _lastSent;
    private TimeSpan _lastSentAt;

    public bool HasPending => _pending.HasValue;

    public void Queue(double position)
    {
        if (double.IsFinite(position)) _pending = Math.Clamp(position, 0, 1);
    }

    public double? Take(TimeSpan now, bool flush = false)
    {
        if (_pending is not { } position) return null;
        if (_lastSent == position)
        {
            _pending = null;
            return null;
        }
        if (!flush && _lastSent.HasValue && now - _lastSentAt < TimeSpan.FromMilliseconds(200))
            return null;

        _pending = null;
        _lastSent = position;
        _lastSentAt = now;
        return position;
    }

    public void Reset()
    {
        _pending = null;
        _lastSent = null;
        _lastSentAt = default;
    }
}
