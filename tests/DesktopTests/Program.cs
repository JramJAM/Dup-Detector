using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DupDetector;
using DupDetector.Core;
using SkiaSharp;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        App.Build().SetupWithLifetime(lifetime);
        var window = new MainWindow { TestInterval = TimeSpan.FromMilliseconds(450) };
        lifetime.MainWindow = window;
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        Dispatcher.UIThread.Post(async () =>
        {
            var scratch = Directory.CreateTempSubdirectory("Gallery-");
            int exit = 1;
            try
            {
                string root = scratch.CreateSubdirectory("Sample Pictures").FullName;
                await Exercise(window, lifetime, root, args.FirstOrDefault());
                exit = 0;
            }
            catch (Exception e) { Console.Error.WriteLine($"FAIL desktop workflow ({e.GetType().Name})"); }
            finally
            {
                window.Close();
                scratch.Delete(true);
                lifetime.Shutdown(exit);
            }
        });
        return lifetime.Start(args);
    }

    private static async Task Exercise(MainWindow w, ClassicDesktopStyleApplicationLifetime life,
        string root, string? captures)
    {
        string FilePath(string relative) => Path.Combine(root, relative);
        void Make(string path, int sample, int day)
        {
            var file = FilePath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var image = new SKBitmap(640, 450);
            using var canvas = new SKCanvas(image);
            var sky = new[] { "#FEA76F", "#6DCAE9", "#A8BFF4", "#76C3A9" };
            var baseColor = new[] { "#283458", "#145A60", "#423871", "#144571" };
            canvas.Clear(SKColor.Parse(sky[sample]));
            using var paint = new SKPaint { IsAntialias = true, Color = SKColor.Parse("#FFF1BA") };
            canvas.DrawCircle(438 - sample * 68, 133, 76, paint);
            for (int layer = 0; layer < 4; layer++)
            {
                paint.Color = SKColor.Parse(baseColor[sample]).WithAlpha((byte)(95 + layer * 50));
                using var mountain = new SKPath();
                mountain.MoveTo(0, 450);
                for (int x = 0; x <= 640; x += 2)
                    mountain.LineTo(x, (float)(205 + 50 * layer + 54 * Math.Cos(x / 84d + sample + 4 * layer)
                        + 14 * Math.Sin(x / 45d + 3 * sample)));
                mountain.LineTo(640, 450);
                canvas.DrawPath(mountain, paint);
            }
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(file, data.ToArray());
            File.SetLastWriteTimeUtc(file, new DateTime(2026, 3, day, 16, 30, 0, DateTimeKind.Utc));
        }
        Make("Amber hills.png", 0, 1);
        Make("Camera/Evening.png", 0, 2);
        Make("Saved/Hills.png", 0, 3);
        Make("Coast.png", 1, 4);
        Make("Saved/Coast copy.png", 1, 5);
        Make("Mountain lake.png", 2, 6);
        Make("Saved/Lake.png", 2, 7);
        Make("Forest.png", 3, 8);
        void Click(string title, Window? owner = null)
        {
            var button = (owner ?? w).GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Content as string == title && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
            if (button == null) throw new Exception($"Button unavailable: {title}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task Wait(Func<bool> ready)
        {
            for (int i = 0; i < 250; i++) { await Task.Delay(40); if (ready()) { await Task.Delay(90); return; } }
            throw new Exception("UI timeout");
        }
        async Task Capture(string name)
        {
            if (captures == null) return;
            Directory.CreateDirectory(captures);
            await Task.Delay(350);
            using var target = new RenderTargetBitmap(new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height));
            target.Render(w);
            target.Save(Path.Combine(captures, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        async Task Accept(string text)
        {
            await Wait(() => life.Windows.Any(d => d != w && d.IsVisible));
            Click(text, life.Windows.Single(d => d != w && d.IsVisible));
            await Task.Delay(180);
        }
        ComboBox ActionSelector() => w.GetVisualDescendants().OfType<ComboBox>()
            .Single(c => c.Items.Cast<string>().Contains("Delete permanently"));
        async Task Confirm(bool automatic, bool cancel)
        {
            var choice = ActionSelector();
            Require(choice.SelectedIndex == 0, "Recovery is the default action");
            choice.SelectedIndex = 1;
            await Task.Delay(120);
            Click(automatic ? "Review automatic deletion" : "Review deletions");
            await Accept("Continue");
            await Wait(() => life.Windows.Any(d => d.Title == "Confirm permanent deletion"));
            var dialog = life.Windows.Single(d => d.Title == "Confirm permanent deletion");
            var controls = dialog.GetVisualDescendants().ToArray();
            var detail = controls.OfType<TextBox>().Single().Text!;
            Require(detail.Contains(root) && detail.Contains(automatic ? "Every minute" : "Run once")
                && detail.Contains(automatic ? "Newest modified" : "Manual selection"), "confirmation scope");
            var delete = controls.OfType<Button>().Single(b => b.Content as string == "Delete permanently");
            Require(!delete.IsEnabled, "permanent deletion requires consent");
            if (!cancel)
            {
                controls.OfType<CheckBox>().Single().IsChecked = true;
                Require(delete.IsEnabled, "explicit consent enables confirmation");
            }
            await Accept(cancel ? "Cancel" : "Delete permanently");
            if (cancel) Require(!w.Busy && ActionSelector().SelectedIndex == 0, "cancel clears consent");
        }
        await Wait(() => w.IsVisible);
        Require(!w.FindControl<Button>("ScanButton")!.IsEnabled, "starts in manual mode with no folder");
        w.OpenFolder(root);
        Require(w.FindControl<TextBlock>("Location")!.Text == "Sample Pictures", "neutral folder label");
        w.FindControl<CheckBox>("Subfolders")!.IsChecked = true;
        Click("Scan folder");
        await Wait(() => !w.Busy && w.GetVisualDescendants().OfType<Image>().Count(i => i.Source != null) >= 7);
        await Capture("review");
        Click("Keep this");
        await Task.Delay(180);
        w.GetVisualDescendants().OfType<CheckBox>().Last(b => b.Content as string == "Select").IsChecked = false;
        var tiles = w.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("group")).ToArray();
        Require(tiles.Length == 3, "three exact groups");
        tiles[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(160);
        Click("Skip group");
        await Task.Delay(150);
        Click("Review moves");
        await Accept("Cancel");
        Require(Engine.ListRecovery(root, default).Items.Count == 0, "cancel confirmation");
        Click("Review moves");
        await Accept("Move to Recovery");
        await Wait(() => !w.Busy);
        Require(!File.Exists(FilePath("Amber hills.png")) && File.Exists(FilePath("Camera/Evening.png"))
            && File.Exists(FilePath("Saved/Hills.png")) && File.Exists(FilePath("Saved/Coast copy.png"))
            && Engine.ListRecovery(root, default).Items.Count == 2, "manual keep, subset and skipped group");
        var replacement = new MainWindow { TestInterval = TimeSpan.FromMilliseconds(450) };
        life.MainWindow = replacement;
        replacement.Show();
        w.Close();
        w = replacement;
        await Wait(() => w.IsVisible);
        Require(!w.FindControl<Button>("ScanButton")!.IsEnabled, "new window has no saved folder");
        w.OpenFolder(root);
        w.FindControl<CheckBox>("Subfolders")!.IsChecked = true;
        Click("Recovery");
        await Wait(() => !w.Busy);
        Click("Select all");
        await Capture("recovery");
        Click("Restore selected");
        await Wait(() => !w.Busy);
        Require(Engine.Scan(root, true, null, default).ImageCount == 8, "restore");
        Click("Automatic");
        await Task.Delay(200);
        var settings = w.GetVisualDescendants().OfType<ComboBox>().ToArray();
        settings[0].SelectedIndex = 1;
        settings[1].SelectedIndex = 1;
        await Capture("automatic");
        Click("Start automatic cleanup");
        await Accept("Start now");
        await Wait(() => !File.Exists(FilePath("Amber hills.png")) && !File.Exists(FilePath("Mountain lake.png")));
        Make("Arrival.png", 0, 10);
        await Wait(() => !File.Exists(FilePath("Saved/Hills.png")));
        Click("Stop");
        await Wait(() => !w.Busy);
        Require(File.Exists(FilePath("Arrival.png")) && Engine.ListRecovery(root, default).Items.Count == 5,
            "repeat with newest rule and new arrival");
        Make("After stop.png", 0, 11);
        await Task.Delay(800);
        Require(File.Exists(FilePath("Arrival.png")), "stopped schedule");
        Console.WriteLine("PASS desktop review, choice, cancellation, restore, automatic repeat and stop");
        Click("Review");
        Click("Scan folder");
        await Wait(() => !w.Busy);
        await Confirm(false, true);
        Require(File.Exists(FilePath("After stop.png")), "manual cancel keeps file");
        await Confirm(false, false);
        await Wait(() => !w.Busy);
        Require(!File.Exists(FilePath("After stop.png")) && File.Exists(FilePath("Arrival.png"))
            && Engine.ListRecovery(root, default).Items.Count == 5, "manual permanent delete");
        Make("Repeat.png", 0, 12);
        Click("Automatic");
        await Task.Delay(180);
        ActionSelector().SelectedIndex = 1;
        w.OpenFolder(Path.Combine(root, "Camera"));
        await Task.Delay(180);
        Require(ActionSelector().SelectedIndex == 0, "folder change resets action");
        w.OpenFolder(root);
        await Task.Delay(180);
        await Confirm(true, true);
        Require(File.Exists(FilePath("Arrival.png")), "automatic cancel keeps file");
        await Confirm(true, false);
        await Wait(() => !File.Exists(FilePath("Arrival.png")));
        Make("Later.png", 0, 13);
        await Wait(() => !File.Exists(FilePath("Repeat.png")));
        Click("Stop");
        await Wait(() => !w.Busy);
        Require(ActionSelector().SelectedIndex == 0, "stop resets automatic action");
        Make("Untouched.png", 0, 14);
        await Task.Delay(800);
        Require(File.Exists(FilePath("Later.png")) && File.Exists(FilePath("Untouched.png"))
            && Engine.ListRecovery(root, default).Items.Count == 5, "permanent repeat stops, Recovery intact");
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        await Task.Delay(250);
        Require(w.ActualThemeVariant == ThemeVariant.Light, "live theme change");
        Console.WriteLine("PASS desktop permanent opt-in, cancellation, manual, automatic repeat, stop, reset and theme");
    }

    private static void Require(bool ok, string label)
    {
        if (!ok) throw new Exception("Failed: " + label);
    }
}
