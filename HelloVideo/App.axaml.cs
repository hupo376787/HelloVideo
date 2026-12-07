using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using HelloVideo.Infrastructure;

namespace HelloVideo;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
            var window = (MainWindow)desktop.MainWindow;
            Program.Router?.SetHandler(paths => Dispatcher.UIThread.Post(() => window.ReceiveExternalOpen(paths)));
            var paths = (desktop.Args ?? []).Select(MediaPath.Normalize).OfType<string>().Where(File.Exists).ToArray();
            if (paths.Length > 0) window.OpenMediaPaths(paths);
            if (this.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
                activatable.Activated += (_, args) =>
                {
                    if (args is not FileActivatedEventArgs files) return;
                    var incoming = files.Files.Select(MediaPath.FromStorageItem).OfType<string>().ToArray();
                    if (incoming.Length > 0) Dispatcher.UIThread.Post(() => window.OpenMediaPaths(incoming));
                };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
