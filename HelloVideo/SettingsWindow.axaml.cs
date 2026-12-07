using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Rendering;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HelloVideo.Infrastructure;
using HelloVideo.ViewModels;

namespace HelloVideo;

public partial class SettingsWindow : Window
{
    private bool _synchronizingAssociation;
    private bool _allowClose;
    private bool _retiring;
    private PixelPoint? _dragStart;
    private PixelPoint _dragOrigin;
    private IPointer? _dragPointer;
    internal bool IsRetiring => _retiring;
    internal event Action<bool>? AssociationChangeRequested;
    internal event Action? RefreshAssociationsRequested;

    public SettingsWindow()
    {
        InitializeComponent();
        RenderOptions.SetTextRenderingMode(SettingsGlass, TextRenderingMode.Antialias);
        SettingsDragHeader.AddHandler(PointerPressedEvent, Header_OnPointerPressed, RoutingStrategies.Tunnel);
        SettingsDragHeader.PointerMoved += Header_OnPointerMoved;
        SettingsDragHeader.PointerReleased += Header_OnPointerReleased;
        SettingsDragHeader.PointerCaptureLost += (_, _) => _dragStart = null;
        FileAssociationsSwitch.IsCheckedChanged += (_, _) =>
        {
            if (!_retiring && !_synchronizingAssociation && DataContext is PlayerViewModel model &&
                !model.AssociationsBusy && ReferenceEquals(FileAssociationsSwitch.DataContext, model) &&
                (FileAssociationsSwitch.IsChecked == true) != model.FileAssociationsEnabled)
                AssociationChangeRequested?.Invoke(FileAssociationsSwitch.IsChecked == true);
        };
        Activated += (_, _) => { if (!_retiring) RefreshAssociationsRequested?.Invoke(); };
        Opened += (_, _) => NativePanelCorners.Apply(this, 10);
        SizeChanged += (_, _) => { if (IsVisible) NativePanelCorners.Apply(this, 10); };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled && !ThemeSelector.IsDropDownOpen)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    internal void SynchronizeAssociation(bool enabled)
    {
        _synchronizingAssociation = true;
        try { FileAssociationsSwitch.SetCurrentValue(ToggleSwitch.IsCheckedProperty, enabled); }
        finally { _synchronizingAssociation = false; }
    }

    private void Header_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_retiring || e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            e.Source is not Visual visual || visual.GetSelfAndVisualAncestors().Any(v => v is Button)) return;
        _dragStart = ((IRenderRoot)this).PointToScreen(e.GetPosition(this));
        _dragOrigin = Position;
        _dragPointer = e.Pointer;
        e.Pointer.Capture(SettingsDragHeader);
        e.Handled = true;
    }
    private void Header_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_retiring || _dragStart is not { } start) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { EndDrag(); return; }
        var screen = ((IRenderRoot)this).PointToScreen(e.GetPosition(this));
        Position = new PixelPoint(_dragOrigin.X + screen.X - start.X, _dragOrigin.Y + screen.Y - start.Y);
        e.Handled = true;
    }
    private void Header_OnPointerReleased(object? sender, PointerReleasedEventArgs e) => EndDrag();
    private void EndDrag()
    {
        _dragStart = null;
        if (_dragPointer?.Captured == SettingsDragHeader) _dragPointer.Capture(null);
        _dragPointer = null;
    }
    private void CloseSettings_OnClick(object? sender, RoutedEventArgs e) => Close();
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Keep the native window alive until the current click/key dispatch ends.
        if (!_allowClose && e.CloseReason != WindowCloseReason.OwnerWindowClosing)
        {
            e.Cancel = true;
            if (!_retiring)
            {
                _retiring = true;
                Dispatcher.UIThread.Post(() => { EndDrag(); _allowClose = true; Close(); }, DispatcherPriority.Background);
            }
        }
        base.OnClosing(e);
    }
    internal void CloseForPlayerShutdown()
    {
        _retiring = true;
        EndDrag();
        _allowClose = true;
        Close();
    }
}
