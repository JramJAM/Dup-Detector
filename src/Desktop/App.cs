using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

[assembly: InternalsVisibleTo("DesktopTests")]
namespace DupDetector;

public sealed partial class App : Application
{
    private string? profile;
    internal Appearance Appearance { get; private set; } = null!;
    [STAThread]
    public static void Main(string[] args) => Build().StartWithClassicDesktopLifetime(args);
    public static AppBuilder Build(string? profile = null)
    {
        var builder = AppBuilder.Configure(() => new App { profile = profile }).UsePlatformDetect();
        // Respect X11 sessions (including an explicitly unset WAYLAND_DISPLAY).
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            builder.UseWaylandWithFallback();
        return builder;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Appearance = new Appearance(profile ?? ThemeLibrary.DefaultDirectory);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += (_, _) => Appearance.Dispose();
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
