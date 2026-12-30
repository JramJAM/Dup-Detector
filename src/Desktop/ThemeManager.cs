// SPDX-FileCopyrightText: 2026 JramJAM
// SPDX-License-Identifier: LicenseRef-MIT-Plus-Commons-Clause-1.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DupDetector.Core;

namespace DupDetector;

internal sealed class ThemeManager : Window
{
    private static readonly FilePickerFileType Json = new("JSON files") { Patterns = ["*.json"] };
    private readonly Appearance appearance;
    private readonly ThemeLibrary library;
    private readonly Button add = new() { Content = "Add themes…", Classes = { "accent" } };
    private readonly Button export = new() { Content = "Export collection…" };
    private readonly Button close = new() { Content = "Close", MinWidth = 88, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Button cancel = new() { Content = "Cancel" };
    private readonly StackPanel rows = new() { Spacing = 6, Margin = new Thickness(0, 0, 8, 0) };
    private readonly StackPanel confirm = new() { Spacing = 8, IsVisible = false };
    private readonly TextBlock prompt = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "secondary" } };
    private JamTheme? pending;
    private bool busy;

    internal ThemeManager(Appearance appearance)
    {
        this.appearance = appearance;
        library = appearance.Library;
        Title = "Add/remove themes";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = Height = 560;
        MinWidth = 340;
        MinHeight = 405;
        if (Screens.Primary is { } monitor)
            MaxHeight = Math.Max(MinHeight, monitor.WorkingArea.Height / monitor.Scaling - 60);

        var header = new StackPanel { Spacing = 8, Children =
        {
            new TextBlock { Text = "Your themes", FontSize = 22, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = "Imports go to User Themes.json. A personal theme with the same ID takes priority over an installed theme.",
                Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap },
            new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { add, export } }
        }};
        var list = new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AutomationProperties.SetName(list, "Installed and personal themes");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(prompt, AutomationLiveSetting.Assertive);
        var remove = new Button { Content = "Remove" };
        confirm.Children.Add(prompt);
        confirm.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Children = { cancel, remove } });
        var footer = new StackPanel { Spacing = 8, Children = { confirm, status, close } };
        Grid.SetRow(list, 1);
        Grid.SetRow(footer, 2);
        Content = new Grid { Margin = new Thickness(20), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 12,
            Children = { header, list, footer } };

        add.Click += async (_, _) => await Run(Choose);
        export.Click += async (_, _) => await Run(() => Export(null));
        close.Click += (_, _) => Close();
        cancel.Click += (_, _) => Reset(null);
        remove.Click += (_, _) =>
        {
            if (pending != null) Populate(library.Remove(pending.Id));
        };
        Closing += (_, e) => e.Cancel = busy;
        Loaded += (_, _) => add.Focus();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (pending != null) Reset(null);
            else if (!busy) Close();
        };
        Populate(library.Warning);
    }

    private void Populate(string? message)
    {
        rows.Children.Clear();
        foreach (var theme in library.Themes.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string name = theme.Name.ReplaceLineEndings(" ");
            string id = theme.Id.ReplaceLineEndings(" ");
            var title = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            string owner = library.OwnerName(theme.Id);
            var info = new TextBlock { Text = $"{theme.Mode} · {owner} · {id}", Classes = { "secondary" }, TextTrimming = TextTrimming.CharacterEllipsis };
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, info } };
            ToolTip.SetTip(labels, $"{name}, {theme.Mode}\n{owner} · {id}");
            var more = new Button { Content = "…", Flyout = ExportMenu(theme), Padding = new Thickness(10, 6) };
            ToolTip.SetTip(more, "Export options");
            AutomationProperties.SetName(more, $"Export {name}, {theme.Mode} ({id})");
            var request = new Button { Content = "Remove…", Padding = new Thickness(12, 6) };
            AutomationProperties.SetName(request, $"Remove {name}, {theme.Mode} ({id})");
            request.Click += (_, _) =>
            {
                pending = theme;
                prompt.Text = $"Remove “{name}” ({theme.Mode}) from {owner}?" +
                    (theme == library.Selected ? " This will restore System Default." : "");
                ToolTip.SetTip(prompt, prompt.Text);
                confirm.IsVisible = true;
                Feedback(null);
                rows.IsEnabled = add.IsEnabled = export.IsEnabled = false;
                cancel.Focus();
            };
            Grid.SetColumn(more, 1);
            Grid.SetColumn(request, 2);
            rows.Children.Add(new Border { Classes = { "card" }, Padding = new Thickness(11), ContextFlyout = more.Flyout,
                Child = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 6, Children = { labels, more, request } } });
        }
        Reset(message);
    }

    private void Feedback(string? message)
    {
        status.Text = message;
        status.IsVisible = !string.IsNullOrEmpty(message);
        ToolTip.SetTip(status, message);
    }

    private void Reset(string? message)
    {
        pending = null;
        confirm.IsVisible = false;
        rows.IsEnabled = add.IsEnabled = close.IsEnabled = true;
        export.IsEnabled = library.Themes.Count > 0;
        Feedback(message ?? (library.Themes.Count == 0 ? "No themes added yet." : null));
        if (IsLoaded) add.Focus();
    }

    private async Task Run(Func<Task> work)
    {
        if (busy || pending != null) return;
        busy = true;
        add.IsEnabled = rows.IsEnabled = export.IsEnabled = close.IsEnabled = false;
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Feedback($"Could not complete the theme operation. {ex.Message}"); }
        finally
        {
            busy = false;
            Reset(status.Text);
        }
    }

    private async Task Choose()
    {
        var files = await appearance.WithScrim(this, () =>
            StorageProvider.OpenFilePickerAsync(new() { Title = "Add themes", FileTypeFilter = [Json] }));
        if (files.Count == 0) return;
        using var file = files[0];
        await Read(LocalPath(file));
    }

    internal Task Import(string path) => Run(() => Read(path));

    private async Task Read(string path)
    {
        Feedback("Reading themes…");
        Populate(await library.ImportAsync(path));
    }

    private MenuFlyout ExportMenu(JamTheme theme)
    {
        var items = new List<MenuItem>();
        void Add(string label, Func<Task> action)
        {
            var item = new MenuItem { Header = label };
            item.Click += async (_, _) => await Run(action);
            items.Add(item);
        }
        if (library.Partner(theme) is { } partner)
        {
            Add("Export light and dark together…", () => Export(theme, true));
            Add("Export light and dark separately…", () => Separate(theme, partner));
        }
        Add("Export theme…", () => Export(theme));
        return new MenuFlyout { ItemsSource = items };
    }

    private static string LocalPath(IStorageItem item) => item.TryGetLocalPath() ?? throw new IOException("Choose a local file or folder.");

    internal static string VariantName(JamTheme theme, JamTheme? partner) =>
        string.Equals(theme.Name, partner?.Name, StringComparison.OrdinalIgnoreCase) ? $"{theme.Name} {theme.Mode}" : theme.Name;

    private async Task Export(JamTheme? theme, bool linked = false)
    {
        string name = theme == null ? ThemeLibrary.DefaultName : linked ? theme.Name : VariantName(theme, library.Partner(theme));
        using var file = await appearance.WithScrim(this, () => StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export to a new JSON file", SuggestedFileName = ThemeLibrary.DefaultFileName(name),
            DefaultExtension = "json", FileTypeChoices = [Json], ShowOverwritePrompt = false
        }));
        if (file == null) return;
        string path = LocalPath(file);
        await Save(Path.GetDirectoryName(path)!, (Path.GetFileName(path), library.Export(theme?.Id, linked)));
    }

    private async Task Separate(JamTheme theme, JamTheme partner)
    {
        var folders = await appearance.WithScrim(this, () =>
            StorageProvider.OpenFolderPickerAsync(new() { Title = "Export light and dark separately" }));
        if (folders.Count == 0) return;
        using var folder = folders[0];
        await Save(LocalPath(folder), (VariantName(theme, partner) + ".json", library.Export(theme.Id)),
            (VariantName(partner, theme) + ".json", library.Export(partner.Id)));
    }

    private async Task Save(string folder, params (string Name, byte[] Content)[] files)
    {
        foreach (var file in files)
        {
            string path = Path.GetFullPath(Path.Combine(folder, file.Name));
            if (Paths.Comparer.Equals(path, library.CollectionPath) || Paths.Comparer.Equals(path, library.InstalledPath))
                throw new IOException("Choose a different file from the app’s theme collection.");
        }
        await Task.Run(() => ExportFiles(folder, files));
        Feedback("Exported " + string.Join(" and ", files.Select(f => f.Name)) + ".");
    }

    internal static void ExportFiles(string folder, params (string Name, byte[] Content)[] files)
    {
        using var paths = new Paths();
        folder = Paths.Root(folder);
        var parent = paths.Hold(folder);
        if (OperatingSystem.IsLinux()) folder = $"/proc/self/fd/{parent.DangerousGetHandle()}";
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, _) in files)
        {
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !ThemeLibrary.CanUseName(name[..^5]))
                throw new IOException("Choose a valid JSON filename or export the themes individually.");
            if (!names.Add(name) || Path.Exists(Path.Combine(folder, name)))
                throw new IOException($"{name} already exists. Choose a different name or folder.");
        }

        // Stage both variants before publishing either. Never replace a file, even if
        // another program creates it after the checks above.
        var staged = new List<string>();
        int published = 0;
        try
        {
            foreach (var (_, bytes) in files)
            {
                string temp = Path.Combine(folder, Path.GetRandomFileName());
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using var stream = new FileStream(temp, options);
                staged.Add(temp);
                stream.Write(bytes);
                stream.Flush(true);
            }
            paths.Validate();
            for (; published < files.Length; published++)
                File.Move(staged[published], Path.Combine(folder, files[published].Name));
        }
        catch (Exception ex) when (published > 0)
        {
            throw new IOException($"Exported {published} of {files.Length} files. {ex.Message}", ex);
        }
        finally
        {
            for (int i = published; i < staged.Count; i++) File.Delete(staged[i]);
        }
    }
}
