using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DupDetector.Core;

namespace DupDetector;

internal sealed partial class MainWindow : Window
{
    private enum View { Review, Auto, Recovery }
    private View current;
    private string root = "";
    private readonly List<string> history = [];
    private CancellationTokenSource? job;
    private bool closing;
    private string lastStatus = "";
    private readonly Button[] tabs;
    private static readonly string[] Rules = ["Oldest modified", "Newest modified", "Shortest path", "Best quality"];
    private static readonly string[] Formats = ["Any format", "JPEG", "PNG", "WebP", "BMP", "GIF"];
    private bool VisualMode => MatchMode.SelectedIndex == 1;
    private static string? Preferred(int index) => index > 0 ? Formats[index] : null;
    private const string VisualWarning = "Visual matches are estimates. Details or metadata can differ even when pictures look alike.";
    private static ComboBox CleanupAction() => Select(["Move to Recovery", "Delete permanently"], 0, "Action for selected duplicates");
    internal bool Busy => job != null;

    public MainWindow()
    {
        InitializeComponent();
        ConfigureLicenseTarget();
        using var stream = typeof(App).Assembly.GetManifestResourceStream("app.png")!;
        var logo = new Bitmap(stream);
        Icon = new WindowIcon(logo);
        Logo.Source = logo;
        MatchMode.ItemsSource = new[] { "Exact files", "Visual matches" };
        MatchMode.SelectedIndex = 0;
        MatchMode.SelectionChanged += (_, _) =>
        {
            ResetReview();
            Tell(VisualMode ? VisualWarning : "Exact files compares every byte. Scan again to see matches.");
            Draw();
        };
        tabs = [ReviewTab, AutoTab, RecoveryTab];
        for (int i = 0; i < tabs.Length; i++)
        {
            var mode = (View)i;
            tabs[i].Click += (_, _) => Switch(mode);
        }
        Browse.Click += async (_, _) =>
        {
            try
            {
                var folders = await Appearance.WithScrim(this, () =>
                    StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose an image folder" }));
                if (folders.Count == 0) return;
                using var folder = folders[0];
                if (folder.TryGetLocalPath() is string path) OpenFolder(path);
                else Tell("Choose a folder on a local drive.");
            }
            catch (Exception) { Tell("Could not open this folder. Check its permissions and try again."); }
        };
        ScanButton.Click += (_, _) => Scan();
        StopButton.Click += (_, _) => Cancel();
        HistoryButton.Click += async (_, _) =>
        {
            await Dialog("Activity", "This folder, this session only. The most recent events appear first.",
                history.AsEnumerable().Reverse().ToArray(), null);
        };
        Subfolders.IsCheckedChanged += (_, _) =>
        {
            ResetReview();
            Tell("Scan scope updated. Scan again to see matches.");
            Draw();
        };
        Closing += (_, e) =>
        {
            if (Busy) { e.Cancel = true; closing = true; Cancel(); }
        };
        Closed += (_, _) => { ClearThumbnails(); logo.Dispose(); };
        ConfigureAppearance();
        Tell(Appearance.Warning ?? "Processing stays on this computer. Recovery is the default action.");
        Switch(View.Review);
    }

    internal void OpenFolder(string path)
    {
        if (Busy) return;
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        history.Clear();
        autoSummary = "No automatic runs for this folder.";
        Location.Text = new DirectoryInfo(root).Name;
        ToolTip.SetTip(Location, root);
        ResetReview();
        rescued = [];
        toRestore.Clear();
        Tell("Ready. Recovery keeps moved files on this drive.");
        Switch(current);
    }

    private void Switch(View view)
    {
        if (Busy) return;
        current = view;
        for (int i = 0; i < tabs.Length; i++) tabs[i].Classes.Set("current", (int)view == i);
        ScanButton.IsVisible = view == View.Review;
        MatchMode.IsVisible = view != View.Recovery;
        Subfolders.IsVisible = view != View.Recovery;
        if (view == View.Recovery && root.Length > 0) LoadRecovery();
        else Draw();
    }

    private void Draw()
    {
        ClearThumbnails();
        Page.Content = current switch
        {
            View.Auto => Automatic(),
            View.Recovery => Recovery(),
            _ => Review()
        };
        LockControls();
    }

    private void LockControls()
    {
        Browse.IsEnabled = MatchMode.IsEnabled = Subfolders.IsEnabled = Navigation.IsEnabled = Page.IsEnabled = !Busy;
        ScanButton.IsEnabled = !Busy && root.Length > 0;
        StopButton.IsVisible = Busy;
        StopButton.IsEnabled = job?.IsCancellationRequested == false;
        Progress.IsIndeterminate = Progress.IsVisible = Busy;
    }

    private void Tell(string text)
    {
        lastStatus = text;
        Status.Text = text;
        ToolTip.SetTip(Status, text);
    }

    private void Log(string text, IReadOnlyList<string>? issues = null)
    {
        int count = issues?.Count ?? 0;
        if (count > 0)
        {
            text += $"   •   {count:N0} issue(s) in Activity";
            if (count > 100) history.Add($"Showing first 100 of {count} issues.");
            history.AddRange(issues!.Take(100).Reverse().Select(LocalMessage));
        }
        history.Add($"{DateTime.Now:T}    {text}");
        if (history.Count > 1000) history.RemoveRange(0, history.Count - 1000);
        Tell(text);
    }

    private void Cancel()
    {
        job?.Cancel();
        Tell("Stopping safely…");
        StopButton.IsEnabled = false;
    }

    private async void Run(Func<CancellationToken, Task> action)
    {
        if (Busy) return;
        using var source = new CancellationTokenSource();
        job = source;
        LockControls();
        try { await action(source.Token); }
        catch (OperationCanceledException) { Log("Stopped. Completed actions remain in effect."); }
        catch (Exception) { Log("Could not finish. Check folder access, then scan again."); }
        finally
        {
            job = null;
            Draw();
            if (closing) Close();
        }
    }

    private Action<string> Reporter(CancellationToken token)
    {
        long next = 0;
        return text =>
        {
            if (Environment.TickCount64 < next) return;
            next = Environment.TickCount64 + 120;
            Dispatcher.UIThread.Post(() =>
            {
                if (job?.Token == token && !token.IsCancellationRequested) Tell(LocalMessage(text));
            });
        };
    }

    private void Scan() => Run(async token =>
    {
        ResetReview();
        Draw();
        bool visual = VisualMode;
        Tell(visual ? "Checking for different versions of the same picture…" : "Looking for exact matches…");
        bool deep = Subfolders.IsChecked == true;
        var settings = ManualSettings;
        var found = await Task.Run(() => Engine.Scan(root, deep, Reporter(token), token, visual));
        token.ThrowIfCancellationRequested();
        scan = found;
        choices = await Task.Run(() => MakeChoices(found, settings, token), token);
        token.ThrowIfCancellationRequested();
        string caution = visual ? "   •   Visual matches and quality are estimates. Check the selections." : "";
        string matches = choices.Length == 1 ? "1 matching group" : $"{choices.Length:N0} matching groups";
        Log($"{found.ImageCount:N0} images scanned   •   {matches}{caution}", found.Issues);
    });

    private Task<bool> ConfirmDeletion(string scope, string schedule, bool deep) =>
        Dialog("Confirm permanent deletion",
            "Deleted pictures bypass Recovery and the system trash. You cannot undo this action in the app.",
            [root, deep ? "Including subfolders" : "This folder only", scope, schedule],
            "Delete permanently", irreversible: true);

    private async Task<bool> Dialog(string title, string message, string[] lines, string? action,
        bool irreversible = false, bool acceptVisual = false)
    {
        var dialog = new Window
        {
            Title = title, Icon = Icon, Width = 680, Height = 465, MinHeight = 330, MinWidth = 460,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var close = Btn(action == null ? "Close" : "Cancel", () => dialog.Close(false));
        close.IsCancel = true;
        var buttons = Across(10, close);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        bool needsConsent = irreversible || acceptVisual;
        var consent = new CheckBox { Content = irreversible ? "I understand these files will be permanently deleted."
            : "I accept the risk of automatic cleanup of visual matches." };
        if (action != null)
        {
            var confirm = Btn(action, () =>
            {
                if (!needsConsent || consent.IsChecked == true) dialog.Close(true);
            }, !irreversible);
            if (needsConsent)
            {
                confirm.IsEnabled = false;
                confirm.FontWeight = FontWeight.Bold;
                consent.IsCheckedChanged += (_, _) => confirm.IsEnabled = consent.IsChecked == true;
            }
            buttons.Children.Add(confirm);
        }
        var details = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            Text = lines.Length == 0 ? "No activity yet." : string.Join("\n\n", lines),
            VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(12)
        };
        AutomationProperties.SetName(details, title);
        var heading = Label(title, 22, true);
        var body = needsConsent
            ? Rows("Auto,Auto,*,Auto,Auto", heading, Label(message, 15, true, "warning"), details, consent, buttons)
            : Rows("Auto,Auto,*,Auto", heading, Label(message), details, buttons);
        body.Margin = new Thickness(24);
        dialog.Content = body;
        return await Appearance.WithScrim(this, () => dialog.ShowDialog<bool>(this));
    }

    private static TextBlock Label(string text, double size = 14, bool bold = false, string? style = null)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
        };
        if (style != null) label.Classes.Add(style);
        return label;
    }

    private static TextBlock Single(string text, double size = 14, bool bold = false, string? style = null)
    {
        var label = Label(text, size, bold, style);
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(label, text);
        return label;
    }
    private static Button Btn(string text, Action click, bool accent = false)
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }
    private static StackPanel Across(double gap, params Control[] children) => Stack(gap, true, children);
    private static StackPanel Down(double gap, params Control[] children) => Stack(gap, false, children);
    private static StackPanel Stack(double gap, bool horizontal, Control[] children)
    {
        var result = new StackPanel { Spacing = gap, Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical };
        foreach (var child in children) result.Children.Add(child);
        return result;
    }
    private static Grid Cols(string sizes, params Control[] children) => LayoutGrid(true, sizes, children);
    private static Grid Rows(string sizes, params Control[] children) => LayoutGrid(false, sizes, children);
    private static Grid LayoutGrid(bool horizontal, string sizes, Control[] children)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        if (horizontal) grid.ColumnDefinitions = new(sizes);
        else grid.RowDefinitions = new(sizes);
        for (int i = 0; i < children.Length; i++)
        {
            if (horizontal) Grid.SetColumn(children[i], i);
            else Grid.SetRow(children[i], i);
            grid.Children.Add(children[i]);
        }
        return grid;
    }
    private static Border Card(Control child, double padding = 16)
    {
        var card = new Border { Child = child, Padding = new Thickness(padding) };
        card.Classes.Add("card");
        return card;
    }
    private static ComboBox Select(string[] names, int index, string accessibleName)
    {
        var box = new ComboBox { ItemsSource = names, SelectedIndex = index, MinWidth = 176, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, accessibleName);
        return box;
    }
    private static string Size(long value)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        double n = value;
        while (n >= 1024 && i < units.Length - 1) { n /= 1024; i++; }
        return i == 0 ? $"{value} B" : $"{n:0.##} {units[i]}";
    }
    private string LocalMessage(string text) => root.Length == 0 ? text :
        text.Replace(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, "",
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            .Replace(root, "Selected folder", StringComparison.Ordinal);

    private string Relative(string path) => Path.GetRelativePath(root, path);
}
