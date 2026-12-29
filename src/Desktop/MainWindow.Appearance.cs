using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace DupDetector;

internal sealed partial class MainWindow
{
    internal Appearance Appearance => ((App)Application.Current!).Appearance;

    private void ConfigureAppearance()
    {
        // Capture modifiers before the button handles release and raises Click.
        bool reset = false;
        AppearanceButton.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            reset = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (e.InitialPressMouseButton == MouseButton.Right)
            {
                e.Handled = true;
                Appearance.Toggle(reset: true);
                reset = false;
            }
        }, RoutingStrategies.Tunnel);
        AppearanceButton.AddHandler(KeyDownEvent, (_, e) => reset = e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            RoutingStrategies.Tunnel);
        AppearanceButton.Click += (_, _) =>
        {
            Appearance.Toggle(reset);
            reset = false;
        };
        PaletteButton.Click += async (_, _) =>
        {
            await Appearance.WithScrim(this, () => new ThemePicker(Appearance) { Icon = Icon }.ShowDialog(this));
            PaletteButton.Focus();
        };
        Appearance.Changed += RefreshAppearance;
        Closed += (_, _) => Appearance.Changed -= RefreshAppearance;
        Header.SizeChanged += (_, _) => FitHeader();
        Scope.SizeChanged += (_, _) => FitHeader();
        RefreshAppearance();
    }

    private void RefreshAppearance()
    {
        AppearanceIcon.Data = (Geometry?)this.FindResource(Appearance.IsDark ? "MoonIcon" : "SunIcon");
        string source = Appearance.HighContrast ? "High contrast" : Appearance.Library.CurrentName;
        string label = $"App appearance, {(Appearance.IsDark ? "Dark" : "Light")} ({source})";
        string help = Appearance.Library.ToggleHelp(Appearance.IsDark) +
            (Appearance.HighContrast ? " High contrast takes priority." : "");
        ToolTip.SetTip(AppearanceButton, label + Environment.NewLine + help);
        AutomationProperties.SetHelpText(AppearanceButton, help);
        AutomationProperties.SetName(AppearanceButton, label);
        if (Appearance.Warning is { } warning && !Busy) Tell(warning);
        if (OperatingSystem.IsWindows())
        {
            TransparencyLevelHint = Appearance.UseMica
                ? [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None] : [WindowTransparencyLevel.None];
            if (Appearance.UseMica)
                Background = new SolidColorBrush(Color.Parse(Appearance.IsDark ? "#e61d2025" : "#ecf4f6f9"));
            else ClearValue(BackgroundProperty);
        }
        FitHeader();
    }

    // Keep the two icon buttons next to the name. Only navigation and scan
    // options can wrap when space is tight or desktop text is enlarged.
    private void FitHeader()
    {
        double available = Header.Bounds.Width;
        if (available <= 0) return;
        bool wrap = available < 490 + 24 * FontSize;
        Grid.SetColumn(Navigation, wrap ? 0 : 2);
        Grid.SetColumnSpan(Navigation, wrap ? 5 : 1);
        Grid.SetRow(Navigation, wrap ? 1 : 0);
        Header.RowSpacing = wrap ? 6 : 0;
        bool compact = available < 340 + 29 * FontSize;
        Grid.SetRow(Subfolders, compact ? 1 : 0);
        Grid.SetColumn(Subfolders, compact ? 0 : 2);
        Grid.SetColumnSpan(Subfolders, compact ? 3 : 1);
        Grid.SetRow(MatchMode, compact ? 1 : 0);
        Grid.SetColumnSpan(Location, compact ? 3 : 1);
        Scope.RowSpacing = compact && Subfolders.IsVisible ? 8 : 0;
    }
}
