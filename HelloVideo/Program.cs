using Avalonia;
using System;
using HelloVideo.Infrastructure;

namespace HelloVideo;

internal static class Program
{
    internal static InstanceRouter? Router { get; private set; }
    [STAThread]
    public static void Main(string[] args)
    {
        var preferences = new PlayerPreferences();
        try
        {
            var paths = args.Select(MediaPath.Normalize).OfType<string>().Where(File.Exists).ToArray();
            Router = InstanceRouter.StartAsync(paths, preferences.Load().AllowMultipleInstances, preferences.FilePath).GetAwaiter().GetResult();
            if (Router.Forwarded) { Router.Dispose(); Router = null; return; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.WriteLine("HelloVideo instance registration: " + ex.Message); }
        _ = PlaybackEngine.WarmUp();
        try { BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        finally { Router?.Dispose(); Router = null; }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
