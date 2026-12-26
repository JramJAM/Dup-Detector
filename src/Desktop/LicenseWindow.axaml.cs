using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DupDetector;

internal sealed partial class LicenseWindow : Window
{
    public LicenseWindow(MainWindow owner)
    {
        InitializeComponent();
        Icon = owner.Icon;
        this[!BackgroundProperty] = owner[!BackgroundProperty];
        this[!ForegroundProperty] = owner[!ForegroundProperty];
        this[!FontSizeProperty] = owner[!FontSizeProperty];
        Notices.Bind(ForegroundProperty, owner.GetResourceObservable("JamTextFillColorSecondaryBrush"));
        using var resource = typeof(App).Assembly.GetManifestResourceStream("DupDetector.License")!;
        using var reader = new StreamReader(resource);
        Terms.Text = reader.ReadToEnd();
        Terms.CaretIndex = 0;
    }

    private void CloseClick(object? sender, RoutedEventArgs e) => Close();
}
