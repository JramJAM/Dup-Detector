using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace DupDetector;

internal sealed partial class Appearance
{
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool ClientAnimation(uint action, uint size, out int enabled, uint flags);

    // A temporary, non-interactive copy of the previous frame fades above
    // the live controls. No frames are written to disk or kept between changes.
    private void BeginFade()
    {
        if (HighContrast || app.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            OperatingSystem.IsWindows() && (!ClientAnimation(0x1042, 0, out int enabled, 0) || enabled == 0)) return;
        foreach (var window in desktop.Windows)
        {
            if (!window.IsVisible || window.WindowState == WindowState.Minimized ||
                OverlayLayer.GetOverlayLayer(window) is not { } layer || layer.Children.OfType<Fade>().Any()) continue;
            var size = PixelSize.FromSize(window.ClientSize, window.RenderScaling);
            if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 9_000_000) continue;
            RenderTargetBitmap? bitmap = null;
            try
            {
                bitmap = new RenderTargetBitmap(size, new Vector(96, 96) * window.RenderScaling);
                bitmap.Render(window);
                var frame = new Fade { Source = bitmap, Width = window.ClientSize.Width, Height = window.ClientSize.Height,
                    IsHitTestVisible = false };
                layer.Children.Add(frame);
                long start = 0;
                DispatcherTimer.Run(() =>
                {
                    if (start == 0) start = Environment.TickCount64;
                    var elapsed = Environment.TickCount64 - start;
                    if (!HighContrast && elapsed < 200 && window.IsVisible)
                    {
                        frame.Opacity = Math.Pow(1 - elapsed / 200d, 2);
                        return true;
                    }
                    layer.Children.Remove(frame);
                    frame.Source = null;
                    bitmap.Dispose();
                    return false;
                }, TimeSpan.FromMilliseconds(16));
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
            {
                bitmap?.Dispose();
                // Theme changes still work on rendering backends without snapshots.
            }
        }
    }

    private sealed class Fade : Image;
}
