using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DupDetector;

internal static class AppearanceTests
{
    private static object Demo(string id, string name, bool dark, params string[] colors)
    {
        var roles = JamTheme.Roles.ToDictionary(role => role, role => role switch
        {
            "appBackground" or "navigationBackground" or "onPrimaryAction" or "onPrimaryHover"
                or "onPrimaryPressed" or "selectedForeground" or "modalScrim" => "s1",
            "surface" or "elevatedSurface" or "inputBackground" or "successBackground"
                or "warningBackground" or "errorBackground" or "informationBackground" => "s2",
            "alternateSurface" or "secondaryAction" or "decorativeBorder" => "s3",
            "primaryAction" or "primaryHover" or "primaryPressed" or "focusIndicator"
                or "selectedBorder" or "selectedBackground" or "controlBorder" or "inputBorder"
                or "navigationFocus" or "graphicAccent" or "linkText" or "linkHover" => "s4",
            _ => "s5"
        });
        return new
        {
            schemaVersion = 2, id, name, appearance = dark ? "dark" : "light",
            swatches = Enumerable.Range(1, 5).ToDictionary(i => "s" + i, i => colors[i - 1]),
            roles
        };
    }

    private static void Check(bool condition, string label)
    {
        if (condition) return;
        Console.Error.WriteLine("FAIL appearance " + label);
        throw new InvalidOperationException(label);
    }

    private static async Task Wait(Func<bool> ready, string label)
    {
        for (int i = 0; i < 100; i++)
        {
            await Task.Delay(45);
            if (ready()) return;
        }
        Check(false, label);
    }

    private static void Click(Button button)
    {
        Check(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, "button unavailable");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static Button ActionButton(Window dialog, string caption) =>
        dialog.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Equals(b.Content, caption));

    private static bool HasBackground(Window window, string color) =>
        window.Background is ISolidColorBrush brush && brush.Color == Color.Parse(color);

    private static async Task Capture(ThemePicker picker, string? captures)
    {
        if (captures == null) return;
        Directory.CreateDirectory(captures);
        await Task.Delay(400);
        // Render only the live picker client. No desktop, profile or file picker is included.
        var size = PixelSize.FromSize(picker.Bounds.Size, 1);
        using (var target = new RenderTargetBitmap(size))
        {
            target.Render(picker);
            target.Save(Path.Combine(captures, "appearance.png"), PngBitmapEncoderOptions.Default);
        }
        Console.WriteLine("PASS captured live theme picker");
        var pause = Path.Combine(captures, "pause");
        var until = Environment.TickCount64 + 30_000;
        while (File.Exists(pause) && Environment.TickCount64 < until) await Task.Delay(100);
    }

    private static void ContrastChecks()
    {
        var poor = Demo("fog", "Fog", false, "#777777", "#777777", "#777777", "#777777", "#777777");
        var theme = new JamTheme(JsonSerializer.SerializeToElement(poor));
        var brushes = Appearance.BrushesFor(theme);
        Color Read(string name) => ((ISolidColorBrush)brushes[name]!).Color;
        void Pair(string text, string fill) =>
            Check(Appearance.Contrast(Read(text), Read(fill)) >= 4.5, "contrast for " + text);
        Pair("JamForeground", "JamBackground");
        Pair("JamWarning", "JamCardBackgroundFillColorDefaultBrush");
        Pair("JamTextFillColorSecondaryBrush", "JamSubtleFillColorSecondaryBrush");
        Pair("JamNavForeground", "JamControlFillColorDefaultBrush");
        Pair("ComboBoxItemForegroundSelected", "ComboBoxItemBackgroundSelected");
        Pair("TextControlForegroundFocused", "TextControlBackgroundFocused");
        Pair("ToolTipForeground", "ToolTipBackground");
        foreach (string control in new[] { "Button", "AccentButton", "ComboBox" })
            foreach (string state in new[] { "", "Disabled", "PointerOver", "Pressed" })
                Pair(control + "Foreground" + state, control + "Background" + state);
        Check(theme.Swatches.All(c => c == Color.Parse("#777777")), "contrast fixes preserve saved colors");
        Console.WriteLine("PASS low contrast palette, text, controls, warnings and interaction states");
    }

    internal static async Task Run(MainWindow w, string scratch, string? captures, string profile)
    {
        ContrastChecks();
        var appearance = w.Appearance;
        var library = appearance.Library;
        var toggle = w.FindControl<Button>("AppearanceButton")!;
        var palette = w.FindControl<Button>("PaletteButton")!;
        var icon = w.FindControl<PathIcon>("AppearanceIcon")!;
        var title = w.FindControl<TextBlock>("AppName")!;
        var app = Application.Current!;
        var source = Path.Combine(scratch, "demo-themes.json");
        var originalWidth = w.Width;

        void Header()
        {
            Rect Bounds(Control c) => new(c.TranslatePoint(default, w)!.Value, c.Bounds.Size);
            var name = Bounds(title);
            var mode = Bounds(toggle);
            var colors = Bounds(palette);
            Check(name.Width > 0 && mode.Width > 0 && colors.Width > 0 &&
                name.Right <= mode.Left + 1 && mode.Right <= colors.Left + 1 && colors.Right <= w.Bounds.Width &&
                mode.Top < name.Bottom && mode.Bottom > name.Top && colors.Top < name.Bottom && colors.Bottom > name.Top,
                "title, mode and palette are visible in order");
            Check(toggle.IsEffectivelyVisible && palette.IsEffectivelyVisible, "header controls visible");
        }

        void Saved(string id, int count)
        {
            var loaded = new ThemeLibrary(profile);
            Check(loaded.Warning == null && loaded.Selected == id && loaded.Themes.Count == count &&
                loaded.HasSavedSelection, "saved selection and theme count");
        }

        async Task<ThemePicker> OpenPicker()
        {
            Click(palette);
            await Wait(() => w.OwnedWindows.OfType<ThemePicker>().Any(p => p.IsVisible && p.Bounds.Width > 0),
                "palette opens");
            var dialog = w.OwnedWindows.OfType<ThemePicker>().Single(p => p.IsVisible);
            Check(dialog.Owner == w && !dialog.ShowInTaskbar, "owned palette");
            await Task.Delay(150);
            return dialog;
        }

        static Button Card(ThemePicker dialog, string id) =>
            dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, id));

        Check(library.Themes.Count == 0 && !library.HasSavedSelection && library.Selected == "system" &&
            !new ThemeLibrary(profile).HasSavedSelection && !File.Exists(source), "clean isolated theme profile");
        Check(!appearance.HighContrast, "ordinary theme session required");
        var demos = new[]
        {
            Demo("tide", "Midnight Tide", true, "#101D2C", "#1B3046", "#30506B", "#72DECD", "#EAF7FF"),
            Demo("grove", "Citrus Grove", false, "#F5F6E6", "#FFFFFF", "#D4E7B6", "#246641", "#1E3529"),
            Demo("violet", "Violet Hour", true, "#20192F", "#342947", "#57446C", "#E1ADF9", "#F8EDFF"),
            Demo("rose", "Desert Rose", false, "#FFF2E8", "#FFFFFF", "#F6CCB7", "#A33B48", "#432633")
        };
        var document = JsonSerializer.Serialize(new { schemaVersion = 2, collectionVersion = "2.0.0", themes = demos });
        try
        {
            await Wait(() => toggle.Bounds.Width > 0 && appearance.IsDark, "initial dark layout");
            Header();
            w.Width = w.MinWidth;
            await Wait(() => Math.Abs(w.Bounds.Width - w.MinWidth) < 2, "compact layout");
            Header();
            w.Width = originalWidth;
            await Wait(() => Math.Abs(w.Bounds.Width - originalWidth) < 2, "restore layout");

            Check(icon.Data is not null && ReferenceEquals(icon.Data, w.FindResource("MoonIcon")), "dark moon");
            Click(toggle);
            await Wait(() => !appearance.IsDark && ReferenceEquals(icon.Data, w.FindResource("SunIcon")), "light sun");
            Saved("light", 0);
            Click(toggle);
            await Wait(() => appearance.IsDark && ReferenceEquals(icon.Data, w.FindResource("MoonIcon")), "dark moon restored");
            Saved("dark", 0);

            File.WriteAllText(source, document);
            library.Import(source);
            library.Import(source);
            Check(library.Themes.Select(t => t.Id).SequenceEqual(["tide", "grove", "violet", "rose"]),
                "four synthetic themes without duplicates");
            Saved("dark", 4);

            var picker = await OpenPicker();
            Click(Card(picker, "tide"));
            await Wait(() => Card(picker, "tide").Classes.Contains("chosen") && appearance.IsDark &&
                HasBackground(w, "#101D2C") && HasBackground(picker, "#101D2C"), "live dark theme and picker");
            Saved("tide", 4);
            Check(library.Themes.All(t => Card(picker, t.Id).Bounds.Width > 200), "preview layout");
            await Capture(picker, captures);
            // Simulate a desktop accessibility event without changing the host.
            var contrast = new Appearance.DesktopState(true, true, false, 200, Colors.Blue,
                Colors.Black, Colors.White, Colors.Yellow, Colors.Black);
            appearance.Refresh(contrast);
            w.UpdateLayout();
            Header();
            Check(!toggle.IsEnabled && HasBackground(picker, "#000000") && w.FontSize == 28 &&
                library.Selected == "tide", "contrast mode takes priority without replacing custom choice");
            appearance.Refresh(contrast with { High = false, Scale = 100 });
            await Wait(() => toggle.IsEnabled && HasBackground(w, "#101D2C"), "custom colors resume");

            Click(Card(picker, "grove"));
            await Wait(() => !appearance.IsDark && HasBackground(w, "#F5F6E6") &&
                HasBackground(picker, "#F5F6E6"), "light palette updates both windows");
            Saved("grove", 4);
            Click(Card(picker, "system"));
            await Wait(() => library.Selected == "system" && library.Current == null &&
                (app.RequestedThemeVariant == null || app.RequestedThemeVariant == ThemeVariant.Default),
                "system preference restored");
            Saved("system", 4);
            Click(Card(picker, "violet"));
            Click(ActionButton(picker, "Done"));
            await Wait(() => !picker.IsVisible && HasBackground(w, "#20192F"), "palette closes with selection");

            var license = new LicenseWindow(w);
            var closed = license.ShowDialog(w);
            await Wait(() => license.IsVisible && HasBackground(license, "#20192F"), "dialog inherits dark palette");
            appearance.Select("tide");
            await Wait(() => HasBackground(license, "#101D2C") && HasBackground(w, "#101D2C"),
                "open dialog updates between two dark themes");
            appearance.Select("rose");
            await Wait(() => license.ActualThemeVariant == ThemeVariant.Light && HasBackground(license, "#FFF2E8")
                && HasBackground(w, "#FFF2E8"), "open dialog switches to light");
            Click(ActionButton(license, "Close"));
            await closed;

            picker = await OpenPicker();
            Check(Card(picker, "rose").Classes.Contains("chosen"), "selected card on reopen");
            Click(ActionButton(picker, "Add/remove themes"));
            await Wait(() => picker.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Remove")),
                "theme manager opens");
            Click(ActionButton(picker, "Remove"));
            Click(ActionButton(picker, "Cancel"));
            Saved("rose", 4);
            for (int remaining = 3; remaining >= 0; remaining--)
            {
                Click(ActionButton(picker, "Remove"));
                Click(ActionButton(picker, "Confirm remove"));
                await Wait(() => library.Themes.Count == remaining, "remove confirmed theme");
                Saved(remaining == 0 ? "system" : "rose", remaining);
            }
            Check(File.ReadAllText(source) == document, "removal preserves original JSON");
            Click(ActionButton(picker, "Back"));
            Click(ActionButton(picker, "Done"));
            await Wait(() => !picker.IsVisible, "manager dismissed");
            Console.WriteLine("PASS appearance controls, theme import, live dialogs, persistence and removal");
        }
        finally
        {
            foreach (var owned in w.OwnedWindows.OfType<Window>().Where(d => d is ThemePicker or LicenseWindow).ToArray())
                owned.Close();
            w.Width = originalWidth;
            appearance.Select("dark");
            if (File.Exists(source)) File.Delete(source);
        }
        await Wait(() => appearance.IsDark && w.ActualThemeVariant == ThemeVariant.Dark &&
            !w.OwnedWindows.OfType<Window>().Any(d => d.IsVisible), "standard dark window restored");
        Saved("dark", 0);
    }
}
