using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DupDetector;

// A fixed album sample. Draw the authored colors without the readability
// adjustments used on real controls and never load the user's pictures.
internal sealed class ThemeSample : Control
{
    private JamTheme theme = null!;
    private static readonly Typeface Bold = new(FontFamily.Default, weight: FontWeight.SemiBold);

    internal void Show(JamTheme value)
    {
        theme = value;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        double scale = Math.Min(Bounds.Width / 288, (Bounds.Height - 24) / 116);
        if (scale <= 0) return;
        double w = Bounds.Width / scale;
        var colors = theme.Swatches.Select(c => new SolidColorBrush(c)).ToArray();
        IBrush Ink(string role) => new SolidColorBrush(theme[role]);
        void Panel(double x, double y, double width, double height, string role, double radius = 4) =>
            context.DrawRectangle(Ink(role), null, new Rect(x, y, width, height), radius, radius);
        void Text(string label, double x, double y, double size, string role = "primaryText") =>
            context.DrawText(new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                Bold, size, Ink(role)), new Point(x, y));

        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            Panel(0, 0, w, 116, "appBackground", 6);
            Panel(6, 6, 65, 104, "navigationBackground");
            Text("Gallery", 13, 13, 13, "navigationText");
            Text("Library", 14, 39, 10, "navigationText");
            Panel(10, 56, 57, 19, "selectedBackground");
            Text("Albums", 14, 59, 10, "selectedForeground");
            Text("Favorites", 14, 83, 10, "navigationText");
            Text("Edit album", 79, 8, 12);
            Panel(w - 65, 7, 57, 17, "successBackground", 8);
            Text("✓  Synced", w - 59, 9, 9, "successForeground");
            Panel(76, 30, w - 82, 80, "surface");
            Text("Album name", w - 106, 36, 10, "secondaryText");
            Panel(w - 106, 52, 94, 19, "inputBackground");
            Text("Weekend away", w - 101, 55, 10, "inputText");
            Panel(w - 106, 80, 44, 20, "secondaryAction");
            Text("Cancel", w - 100, 83, 10, "onSecondaryAction");
            Panel(w - 57, 80, 45, 20, "primaryAction");
            Text("Save", w - 46, 83, 10, "onPrimaryAction");

            using (context.PushTransform(Matrix.CreateScale((w - 194) / 100, 1) * Matrix.CreateTranslation(81, 35)))
            {
                context.DrawRectangle(colors[4], null, new Rect(0, 0, 100, 70), 4, 4);
                context.DrawEllipse(colors[2], null, new Point(68, 19), 10, 10);
                context.DrawGeometry(colors[3], null, Distant);
                context.DrawGeometry(colors[0], null, Near);
                context.DrawGeometry(colors[1], null, Lake);
            }
        }
        double step = (Bounds.Width + 3) / 5;
        for (int i = 0; i < colors.Length; i++)
            context.DrawRectangle(colors[i], new Pen(Brushes.Gray, .6), new Rect(i * step, Bounds.Height - 15, step - 3, 14), 3, 3);
    }

    private static readonly Geometry Distant = Geometry.Parse("M0,35 L19,14 30,24 36,19 61,43 84,22 100,36 V67 H0 Z");
    private static readonly Geometry Near = Geometry.Parse("M0,24 L12,27 38,42 63,48 85,33 100,30 V68 H0 Z");
    private static readonly Geometry Lake = Geometry.Parse("M0,56 Q24,46 58,50 L100,43 V67 Q100,70 96,70 H4 Q0,70 0,66 Z");
}
