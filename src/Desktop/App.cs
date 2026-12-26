using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

[assembly: InternalsVisibleTo("DesktopTests")]
namespace DupDetector;

public sealed class App : Application
{
    [STAThread]
    public static void Main(string[] args) => Build().StartWithClassicDesktopLifetime(args);
    public static AppBuilder Build() => AppBuilder.Configure<App>().UsePlatformDetect();

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
