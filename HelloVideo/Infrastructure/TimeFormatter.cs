namespace HelloVideo.Infrastructure;

internal static class TimeFormatter
{
    public static string Format(long milliseconds)
    {
        if (milliseconds < 0)
        {
            milliseconds = 0;
        }

        var value = TimeSpan.FromMilliseconds(milliseconds);
        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes:00}:{value.Seconds:00}";
    }
}
