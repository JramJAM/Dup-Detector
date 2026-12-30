using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Win32;

namespace DupDetector;

internal sealed partial class Appearance : IDisposable
{
    private readonly Application app = Application.Current!;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private ResourceDictionary? overlay;
    private DesktopState? last;
    private bool applying;
    internal ThemeLibrary Library { get; }
    public event Action? Changed;
    public bool HighContrast => last?.High == true;
    public bool IsDark => app.ActualThemeVariant == ThemeVariant.Dark;
    public bool UseMica => last?.Mica == true && Library.Selected == null;
    public string? Warning => Library.Warning;

    public Appearance(string directory, string? defaultPath = null)
    {
        Library = new ThemeLibrary(directory, defaultPath);
        Library.Changed += ApplyChoice;
        Library.AppearanceChanging += BeginFade;
        Refresh(Desktop(), force: true);
        app.ActualThemeVariantChanged += VariantChanged;
        timer.Tick += Poll;
        timer.Start();
    }

    private void ApplyChoice() => Refresh(Desktop(), force: true);
    public void Toggle(bool reset = false) => Library.ToggleAppearance(IsDark, reset);

    internal Task WithScrim(Window owner, Func<Task> show) =>
        WithScrim(owner, async () => { await show(); return true; });

    internal async Task<T> WithScrim<T>(Window owner, Func<Task<T>> show)
    {
        if (OverlayLayer.GetOverlayLayer(owner) is not { } layer) return await show();
        var scrim = new Border { IsHitTestVisible = false };
        void Dim()
        {
            var theme = HighContrast ? null : Library.Selected;
            scrim.Background = theme == null ? null : new SolidColorBrush(theme["modalScrim"], theme.ScrimOpacity);
            scrim.Width = owner.ClientSize.Width;
            scrim.Height = owner.ClientSize.Height;
        }
        void Resize(object? sender, SizeChangedEventArgs e) => Dim();
        Dim();
        layer.Children.Add(scrim);
        owner.SizeChanged += Resize;
        Changed += Dim;
        try { return await show(); }
        finally
        {
            owner.SizeChanged -= Resize;
            Changed -= Dim;
            layer.Children.Remove(scrim);
        }
    }

    public void Dispose()
    {
        Library.Changed -= ApplyChoice;
        Library.AppearanceChanging -= BeginFade;
        timer.Stop();
        timer.Tick -= Poll;
        app.ActualThemeVariantChanged -= VariantChanged;
    }

    private void Poll(object? sender, EventArgs e) => Refresh(Desktop());
    private void VariantChanged(object? sender, EventArgs e) => Refresh(Desktop(), variantChanged: true);

    // Avalonia Fluent follows the platform theme and accent, including live changes.
    // Windows also exposes text scaling and contrast themes outside the app palette.
    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);
    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfoW(uint action, uint size, ref ContrastInfo info, uint flags);
    [StructLayout(LayoutKind.Sequential)]
    private struct ContrastInfo { public uint Size, Flags; public nint Scheme; }

    internal sealed record DesktopState(bool High, bool Dark, bool Mica, int Scale, Color Accent,
        Color Paper, Color Ink, Color Selection, Color SelectedInk);

    private DesktopState Desktop()
    {
        var colors = app.PlatformSettings?.GetColorValues();
        bool dark = colors?.ThemeVariant == PlatformThemeVariant.Dark;
        bool high = colors?.ContrastPreference == ColorContrastPreference.High;
        bool transparent = false;
        int scale = 100;
        Color paper = dark ? Colors.Black : Colors.White, ink = dark ? Colors.White : Colors.Black;
        Color selection = ink, selectedInk = paper;
        if (OperatingSystem.IsWindows())
        {
            var contrast = new ContrastInfo { Size = (uint)Marshal.SizeOf<ContrastInfo>() };
            high |= SystemParametersInfoW(0x42, contrast.Size, ref contrast, 0) && (contrast.Flags & 1) != 0;
            if (high)
            {
                paper = SystemColor(5);
                ink = SystemColor(8);
                selection = SystemColor(13);
                selectedInk = SystemColor(14);
                dark = Luminance(paper) < Luminance(ink);
            }
            try
            {
                transparent = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "EnableTransparency", 1) is 1;
                scale = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility",
                    "TextScaleFactor", 100) as int? ?? 100;
            }
            catch (Exception) { /* Use platform defaults if Personalization cannot be read. */ }
        }
        bool mica = transparent && !high && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        return new(high, dark, mica, scale, colors?.AccentColor1 ?? Color.Parse("#0078d4"),
            paper, ink, selection, selectedInk);
    }

    private static Color SystemColor(int index)
    {
        uint rgb = GetSysColor(index);
        return Color.FromRgb((byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16));
    }

    internal void Refresh(DesktopState state, bool force = false, bool variantChanged = false)
    {
        if (applying) return;
        if (!force && !variantChanged && state == last) return;
        applying = true;
        try
        {
            var theme = Library.Selected;
            if (force || state.High || HighContrast)
            {
                app.RequestedThemeVariant = state.High ? state.Dark ? ThemeVariant.Dark : ThemeVariant.Light :
                    theme != null ? theme.Dark ? ThemeVariant.Dark : ThemeVariant.Light :
                    Library.Mode switch
                    {
                        AppAppearance.Light => ThemeVariant.Light,
                        AppAppearance.Dark => ThemeVariant.Dark,
                        _ => ThemeVariant.Default
                    };
            }
            last = state;
            var next = state.High || theme == null ? DesktopBrushes(state) : BrushesFor(theme);
            next["JamFontSize"] = 14 * Math.Clamp(state.Scale / 100.0, 1, 2.25);
            // A single app-level overlay keeps owned windows and Fluent popups in sync.
            var dictionaries = app.Resources.MergedDictionaries;
            dictionaries.Add(next);
            if (overlay != null) dictionaries.Remove(overlay);
            overlay = next;
        }
        finally { applying = false; }
        Changed?.Invoke();
    }

    private ResourceDictionary DesktopBrushes(DesktopState state)
    {
        var resources = new ResourceDictionary();
        void Put(string key, string night, string day, Color contrast) =>
            resources[key] = new SolidColorBrush(state.High ? contrast : Color.Parse(IsDark ? night : day));
        Put("JamBackground", "#1d2025", "#f4f6f9", state.Paper);
        Put("JamForeground", "#f5f6f8", "#191d22", state.Ink);
        Put("JamCardBackgroundFillColorDefaultBrush", "#292d33", "#ffffff", state.Paper);
        Put("JamCardStrokeColorDefaultBrush", "#41464e", "#dadfe5", state.Ink);
        Put("JamTextFillColorSecondaryBrush", "#bac3cf", "#4b5663", state.Ink);
        Put("JamControlFillColorDefaultBrush", "#373e47", "#ffffff", state.Selection);
        Put("JamSubtleFillColorSecondaryBrush", "#373e47", "#e9f0f8", state.Paper);
        Put("JamWarning", "#ffb49e", "#9c3116", state.Ink);
        byte Tint(byte c) => (byte)(IsDark ? 133 + c * 0.47 : c * 0.49);
        var a = state.Accent;
        Color accent = Color.FromRgb(Tint(a.R), Tint(a.G), Tint(a.B));
        var card = ((SolidColorBrush)resources["JamCardBackgroundFillColorDefaultBrush"]!).Color;
        var nav = ((SolidColorBrush)resources["JamControlFillColorDefaultBrush"]!).Color;
        if (Contrast(accent, card) < 4.5 || Contrast(accent, nav) < 4.5)
            accent = ((SolidColorBrush)resources["JamForeground"]!).Color;
        resources["JamAccentTextFillColorPrimaryBrush"] = new SolidColorBrush(state.High ? state.Ink : accent);
        resources["JamNavForeground"] = new SolidColorBrush(state.High ? state.SelectedInk : accent);
        if (state.High)
        {
            foreach (var key in new[] { "SystemControlForegroundBaseHighBrush", "SystemControlFocusVisualPrimaryBrush",
                "SystemControlDescriptionTextForegroundBrush", "ButtonForeground", "ButtonBorderBrush", "TextControlForeground",
                "ComboBoxForeground", "ToolTipForeground" }) resources[key] = new SolidColorBrush(state.Ink);
            foreach (var key in new[] { "ButtonBackground", "TextControlBackground", "ComboBoxBackground",
                "ToolTipBackground" }) resources[key] = new SolidColorBrush(state.Paper);
            resources["AccentButtonBackground"] = new SolidColorBrush(state.Selection);
            resources["AccentButtonForeground"] = new SolidColorBrush(state.SelectedInk);
        }
        return resources;
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte value)
        {
            double c = value / 255d;
            return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    internal static double Contrast(Color a, Color b)
    {
        double ratio = (Luminance(a) + .05) / (Luminance(b) + .05);
        return Math.Max(ratio, 1 / ratio);
    }

    // A Theme Builder export can assign the same swatch to the label and
    // background. Keep the imported mappings intact and adapt only rendering.
    internal static Color Readable(JamTheme theme, string role, Color fill)
    {
        if (Contrast(theme[role], fill) >= 4.5) return theme[role];
        Color best = theme.Swatches.MaxBy(color => Contrast(color, fill));
        if (Contrast(best, fill) >= 4.5) return best;
        return Contrast(Colors.Black, fill) >= 4.5 ? Colors.Black : Colors.White;
    }

    internal static ResourceDictionary BrushesFor(JamTheme t)
    {
        var resources = new ResourceDictionary();
        void Set(Color color, params string[] keys)
        {
            var brush = new SolidColorBrush(color);
            foreach (string key in keys) resources[key] = brush;
        }

        Color surface = t["surface"];
        Color ink = Readable(t, "primaryText", surface);
        Color Paper(string role) => Contrast(t[role], ink) >= 4.5 ? t[role] : surface;
        Color page = Paper("appBackground"), canvas = Paper("alternateSurface");
        Color Detail(string role, double threshold = 4.5) =>
            new[] { surface, canvas, page }.All(c => Contrast(t[role], c) >= threshold) ? t[role] : ink;
        Color focus = Detail("focusIndicator", 3);
        Color accent = Detail("selectedBorder", 3);
        Set(page, "JamBackground", "SystemRegionBrush");
        Set(surface, "JamCardBackgroundFillColorDefaultBrush", "SystemControlBackgroundAltHighBrush");
        Set(canvas, "JamSubtleFillColorSecondaryBrush");
        Set(t["selectedBackground"], "JamControlFillColorDefaultBrush");
        Set(Readable(t, "selectedForeground", t["selectedBackground"]), "JamNavForeground");
        Set(Detail("linkText"), "JamAccentTextFillColorPrimaryBrush");
        Set(ink, "JamForeground", "SystemControlForegroundBaseHighBrush", "SystemControlPageTextBaseHighBrush");
        Set(Detail("secondaryText"), "JamTextFillColorSecondaryBrush", "SystemControlDescriptionTextForegroundBrush");
        Set(t["decorativeBorder"], "JamCardStrokeColorDefaultBrush");
        Set(Detail("warningForeground"), "JamWarning");
        Set(accent, "SystemControlHighlightAccentBrush", "SystemControlForegroundAccentBrush",
            "SystemControlBackgroundAccentBrush");
        Set(focus, "SystemControlFocusVisualPrimaryBrush", "TextControlBorderBrushFocused");
        Set(surface, "SystemControlFocusVisualSecondaryBrush");

        void Pair(string prefix, string state, string fillRole, string textRole, Color border)
        {
            Color fill = t[fillRole];
            Set(fill, prefix + "Background" + state);
            Set(Readable(t, textRole, fill), prefix + "Foreground" + state);
            Set(border, prefix + "BorderBrush" + state);
        }
        foreach (string control in new[] { "Button", "AccentButton", "ToggleButton" })
        {
            if (control == "AccentButton")
                Pair(control, "", "primaryAction", "onPrimaryAction", t["primaryAction"]);
            else Pair(control, "", "secondaryAction", "onSecondaryAction", t["controlBorder"]);
            Pair(control, "PointerOver", "primaryHover", "onPrimaryHover", focus);
            Pair(control, "Pressed", "primaryPressed", "onPrimaryPressed", focus);
            Pair(control, "Disabled", "surface", "disabledText", t["decorativeBorder"]);
        }
        foreach (string state in new[] { "", "PointerOver", "Pressed" })
        {
            Pair("ToggleButton", "Checked" + state, "selectedBackground", "selectedForeground", accent);
            Pair("ComboBox", state, "inputBackground", "inputText", state == "" ? t["inputBorder"] : focus);
            Pair("ComboBoxItem", "Selected" + state, "selectedBackground", "selectedForeground", accent);
            Pair("ComboBoxItem", state, state == "" ? "elevatedSurface" : "primaryHover",
                state == "" ? "primaryText" : "onPrimaryHover", t["controlBorder"]);
            Set(ink, "CheckBoxForegroundChecked" + state, "CheckBoxForegroundUnchecked" + state);
            Set(t["primaryAction"], "CheckBoxCheckBackgroundFillChecked" + state);
            Set(Readable(t, "onPrimaryAction", t["primaryAction"]), "CheckBoxCheckGlyphForegroundChecked" + state);
        }
        foreach (string state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            Pair("TextControl", state, "inputBackground", "inputText", state == "" ? t["inputBorder"] : focus);
            Set(Readable(t, "placeholder", t["inputBackground"]), "TextControlPlaceholderForeground" + state);
        }
        Pair("ComboBox", "Disabled", "surface", "disabledText", t["decorativeBorder"]);
        Set(Detail("disabledText"), "CheckBoxForegroundCheckedDisabled", "CheckBoxForegroundUncheckedDisabled");
        Set(Readable(t, "inputText", t["inputBackground"]), "ComboBoxDropDownGlyphForeground");
        Set(t["elevatedSurface"], "ComboBoxDropDownBackground", "ToolTipBackground", "MenuFlyoutPresenterBackground");
        Set(Readable(t, "primaryText", t["elevatedSurface"]), "ToolTipForeground", "MenuFlyoutItemForeground");
        Set(t["controlBorder"], "ComboBoxDropDownBorderBrush", "ToolTipBorderBrush", "MenuFlyoutPresenterBorderBrush");
        Set(Detail("secondaryText", 3), "ScrollBarForeground", "ScrollBarPanningThumbBackground");
        Set(accent, "ProgressBarForeground", "ScrollBarThumbFillPointerOver", "ScrollBarThumbFillPressed");
        return resources;
    }
}
