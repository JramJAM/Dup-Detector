using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Win32;

namespace DupDetector;

internal sealed partial class MainWindow
{
    // Avalonia Fluent follows the platform theme and accent, including live changes.
    // Windows also exposes text scaling and contrast themes outside the app palette.
    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);
    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfoW(uint action, uint size, ref HighContrast info, uint flags);
    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast { public uint Size, Flags; public nint Scheme; }

    private void ConfigureAppearance()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        string? last = null;
        void Refresh()
        {
            bool dark = ActualThemeVariant == ThemeVariant.Dark;
            bool high = false, transparent = false;
            int scale = 100;
            if (OperatingSystem.IsWindows())
            {
                var contrast = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
                high = SystemParametersInfoW(0x42, contrast.Size, ref contrast, 0) && (contrast.Flags & 1) != 0;
                try
                {
                    transparent = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                        "EnableTransparency", 1) is 1;
                    scale = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility",
                        "TextScaleFactor", 100) as int? ?? 100;
                }
                catch (Exception) { /* Use platform defaults if Personalization cannot be read. */ }
            }
            var accent = Application.Current?.PlatformSettings?.GetColorValues().AccentColor1 ?? Color.Parse("#0078d4");
            string state = $"{dark}/{high}/{transparent}/{scale}/{accent}";
            if (high) state += $"/{GetSysColor(5)}/{GetSysColor(8)}/{GetSysColor(13)}";
            if (state == last) return;
            last = state;
            bool mica = transparent && !high && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
            TransparencyLevelHint = mica ? [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None] : [WindowTransparencyLevel.None];
            FontSize = 14 * Math.Clamp(scale / 100.0, 1, 2.25);
            SolidColorBrush Brush(string night, string day, int system) =>
                high ? SystemBrush(system) : new(Color.Parse(dark ? night : day));
            Background = Brush(mica ? "#e61d2025" : "#1d2025", mica ? "#ecf4f6f9" : "#f4f6f9", 5);
            Foreground = Brush("#f5f6f8", "#191d22", 8);
            Resources["JamCardBackgroundFillColorDefaultBrush"] = Brush("#292d33", "#ffffff", 5);
            Resources["JamCardStrokeColorDefaultBrush"] = Brush("#41464e", "#dadfe5", 8);
            Resources["JamTextFillColorSecondaryBrush"] = Brush("#bac3cf", "#4b5663", 8);
            Resources["JamControlFillColorDefaultBrush"] = Brush("#373e47", "#ffffff", 5);
            Resources["JamSubtleFillColorSecondaryBrush"] = Brush("#373e47", "#e9f0f8", 5);
            // Blend the system accent toward the foreground for small text.
            byte Tint(byte c) => (byte)(dark ? 133 + c * 0.47 : c * 0.49);
            Resources["JamAccentTextFillColorPrimaryBrush"] = high ? SystemBrush(8) :
                new SolidColorBrush(Color.FromRgb(Tint(accent.R), Tint(accent.G), Tint(accent.B)));
        }
        Refresh();
        ActualThemeVariantChanged += (_, _) => Refresh();
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    private static SolidColorBrush SystemBrush(int index)
    {
        uint rgb = GetSysColor(index);
        return new(Color.FromRgb((byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16)));
    }
}
