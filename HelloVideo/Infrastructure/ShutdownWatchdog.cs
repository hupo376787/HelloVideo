namespace HelloVideo.Infrastructure;

// Last resort for an unresponsive native decoder/driver during an explicit
// application exit. Normal shutdown always disposes resources and cancels this.
internal sealed class ShutdownWatchdog : IDisposable
{
    private readonly Timer _timer;
    private int _finished;
    public ShutdownWatchdog(TimeSpan timeout, Action timedOut)
    {
        _timer = new Timer(_ =>
        {
            if (Interlocked.CompareExchange(ref _finished, 1, 0) == 0) timedOut();
        }, null, timeout, Timeout.InfiniteTimeSpan);
    }
    public void Dispose()
    {
        Interlocked.Exchange(ref _finished, 1);
        _timer.Dispose();
    }
}
