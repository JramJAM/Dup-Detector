using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace DupDetector;

internal sealed class ThemeSample : Grid
{
    internal ThemeSample()
    {
        RowDefinitions = new("*,Auto");
        RowSpacing = 9;
    }

    private static Geometry IconData(string name) => (Geometry)Application.Current!.Resources[name]!;

    // A miniature workspace built exclusively from shared icons and theme colors.
    internal void Show(JamTheme theme)
    {
        Children.Clear();
        var strip = new UniformGrid { Rows = 1, ColumnSpacing = 4, Height = 15 };
        foreach (var color in theme.Swatches)
            strip.Children.Add(new Border
            {
                Background = new SolidColorBrush(color), CornerRadius = new CornerRadius(3),
                BorderBrush = new SolidColorBrush(Colors.Gray, .6), BorderThickness = new Thickness(1)
            });
        var row = new DockPanel();
        var action = new Border
        {
            Background = new SolidColorBrush(theme["primaryAction"]), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(16, 7),
            Child = new TextBlock
            {
                Text = "Scan folder", FontWeight = FontWeight.SemiBold, FontSize = 15,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Appearance.Readable(theme, "onPrimaryAction", theme["primaryAction"]))
            }
        };
        DockPanel.SetDock(action, Dock.Right);
        row.Children.Add(action);
        row.Children.Add(new Border
        {
            Background = new SolidColorBrush(theme["surface"]), CornerRadius = new CornerRadius(5),
            Margin = new Thickness(0, 0, 8, 0),
            Child = new PathIcon
            {
                Data = IconData("ImageIcon"), Width = 38, Height = 38, Margin = default,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = new SolidColorBrush(Appearance.Readable(theme, "primaryText", theme["surface"]))
            }
        });
        SetRow(strip, 1);
        Children.Add(new Border
        {
            Background = new SolidColorBrush(theme["appBackground"]), CornerRadius = new CornerRadius(6),
            Child = row, Padding = new Thickness(10)
        });
        Children.Add(strip);
    }
}
