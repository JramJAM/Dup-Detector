using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace DupDetector;

internal sealed partial class MainWindow
{
    private IPointer? licensePointer;
    private Point licenseStart;

    private void ConfigureLicenseTarget()
    {
        Opened += AttachFullscreenInput;
        // Leave implicit capture on the hit target until mouse-up.
        LicenseTarget.AddHandler(PointerPressedEvent, LicensePressed, RoutingStrategies.Bubble, true);
        LicenseTarget.AddHandler(PointerMovedEvent, LicenseMoved, RoutingStrategies.Bubble, true);
        LicenseTarget.AddHandler(PointerReleasedEvent, LicenseReleased, RoutingStrategies.Bubble, true);
        LicenseTarget.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == licensePointer) licensePointer = null;
        };
        Deactivated += (_, _) => licensePointer = null;
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key is Key.LeftShift or Key.RightShift) licensePointer = null;
        }, RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
                licensePointer = null;
        }, RoutingStrategies.Tunnel, true);
    }

    private void AttachFullscreenInput(object? sender, EventArgs args)
    {
        // Avalonia draws its hover title bar above the window in full screen.
        // That layer is a sibling of the window, so listen at their common host.
        if (this.GetVisualParent() is not Interactive host) return;
        Opened -= AttachFullscreenInput;
        host.AddHandler(PointerPressedEvent, (s, e) =>
        {
            if (WindowState != WindowState.FullScreen || e.Source is not Visual source ||
                this.IsVisualAncestorOf(source)) return;

            LicensePressed(s, e);
            // Only redirect a qualifying press. The existing target then owns
            // motion, cancellation and release, even if the title bar retracts.
            if (licensePointer == e.Pointer) e.Pointer.Capture(LicenseTarget);
        }, RoutingStrategies.Tunnel);
    }

    private bool InLicenseArea(PointerPoint point)
    {
        var buttons = point.Properties;
        return !buttons.IsRightButtonPressed && !buttons.IsMiddleButtonPressed &&
            !buttons.IsXButton1Pressed && !buttons.IsXButton2Pressed &&
            point.Position.X >= 0 && point.Position.X < LicenseTarget.Width &&
            point.Position.Y >= 0 && point.Position.Y < LicenseTarget.Height;
    }

    private bool StillClick(PointerPoint point) =>
        InLicenseArea(point) && ((Vector)(point.Position - licenseStart)).Length < 4;

    private void LicensePressed(object? sender, PointerPressedEventArgs e)
    {
        licensePointer = null;
        var point = e.GetCurrentPoint(LicenseTarget);
        if (e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.Shift ||
            !InLicenseArea(point) || point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;

        licensePointer = e.Pointer;
        licenseStart = point.Position;
        e.Handled = true;
    }

    private void LicenseMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer == licensePointer && (e.KeyModifiers != KeyModifiers.Shift ||
            !StillClick(e.GetCurrentPoint(LicenseTarget)))) licensePointer = null;
    }

    private void LicenseReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != licensePointer) return;
        licensePointer = null;
        e.Handled = true;
        var point = e.GetCurrentPoint(LicenseTarget);
        if (e.KeyModifiers != KeyModifiers.Shift || !StillClick(point) ||
            point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased) return;

        // Let Avalonia finish routing mouse-up before changing focus.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && IsActive && !OwnedWindows.OfType<LicenseWindow>().Any())
                _ = Appearance.WithScrim(this, () => new LicenseWindow(this).ShowDialog(this));
        });
    }
}
