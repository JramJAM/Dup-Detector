using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace DupDetector;

internal sealed class ThemePicker : Window
{
    private readonly Appearance appearance;
    private ThemeLibrary Library => appearance.Library;
    private readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock status = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid choices = new() { RowSpacing = 14, ColumnSpacing = 14, Margin = new Thickness(4, 4, 14, 4) };
    private readonly ScrollViewer viewport = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly Button manage = new() { Content = "Add/remove themes" };
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
    private IReadOnlyList<JamTheme>? catalog;
    private bool compact;
    internal sealed record Card(Grid Root, Button Option, PalettePreview? Preview, Button? Toggle, PathIcon Check,
        ThemeSample? Sample, Action Render);
    internal readonly List<Card> Cards = [];
    internal int Columns => choices.ColumnDefinitions.Count;

    public ThemePicker(Appearance appearance)
    {
        this.appearance = appearance;
        Library.Reload();
        Title = "Color themes  ·  JAM Dup Detector";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        MinWidth = 330;
        MinHeight = 310;
        if (Screens.Primary is { } monitor)
        {
            MaxHeight = Math.Max(MinHeight, monitor.WorkingArea.Height / monitor.Scaling - 55);
            MaxWidth = Math.Max(MinWidth, monitor.WorkingArea.Width / monitor.Scaling - 20);
        }
        compact = Library.Themes.Count == 0;
        SizeDialog();
        var layout = new DockPanel { Margin = new Thickness(20, 16) };
        var header = new WrapPanel { Margin = new Thickness(4, 0, 4, 12) };
        header.Children.Add(new TextBlock { Text = "Color themes", FontSize = 23, FontWeight = FontWeight.Bold,
            Margin = new Thickness(0, 0, 16, 0) });
        header.Children.Add(hint);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var footer = new DockPanel { Margin = new Thickness(4, 12, 4, 0) };
        var done = new Button { Content = "Done", Classes = { "accent" }, MinWidth = 80 };
        actions.Children.Add(manage);
        actions.Children.Add(done);
        footer.Children.Add(actions);
        footer.Children.Add(status);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        AutomationProperties.SetName(choices, "Color themes");
        viewport.Content = choices;
        viewport.SizeChanged += (_, _) => Reflow();
        layout.Children.Add(viewport);
        Content = layout;

        manage.Click += async (_, _) =>
        {
            await appearance.WithScrim(this, () => new ThemeManager(appearance) { Icon = Icon }.ShowDialog(this));
            manage.Focus();
        };
        done.Click += (_, _) => Close();
        AddHandler(KeyDownEvent, Navigate, RoutingStrategies.Tunnel);
        appearance.Changed += Refresh;
        Closed += (_, _) => appearance.Changed -= Refresh;
        Refresh();
        Loaded += (_, _) =>
        {
            Reflow();
            var card = Cards.FirstOrDefault(c => c.Check.IsVisible) ?? Cards[0];
            card.Option.Focus();
            Reveal(card);
        };
    }

    private void SizeDialog()
    {
        Width = Math.Min(MaxWidth, compact ? 640 : 1056);
        Height = Math.Min(MaxHeight, compact ? 310 : 730);
    }

    private void Refresh()
    {
        bool arrange = false;
        if (catalog != Library.Themes)
        {
            catalog = Library.Themes;
            if (compact && catalog.Count > 0)
            {
                compact = false;
                SizeDialog();
            }
            var previews = Library.CreatePreviews(appearance.IsDark, Cards.Select(c => c.Preview));
            choices.Children.Clear();
            Cards.Clear();
            Add(null);
            foreach (var preview in previews) Add(preview);
            arrange = true;
        }
        foreach (var card in Cards)
        {
            if (card.Preview?.FollowMode(appearance.IsDark) == true)
            {
                card.Render();
                arrange |= card.Preview.ChangesName;
            }
            Mark(card);
        }
        if (arrange) SortCards();
        hint.Text = appearance.HighContrast ? "High contrast is active. Your choice will apply when it ends."
            : catalog.Count == 0 ? "Use Add/remove themes to import a JSON theme or collection."
            : Cards.Any(c => c.Toggle != null) ? "Use the sun or moon to preview. Select a card to apply it."
            : "Choose a theme to apply it immediately.";
        status.Text = Library.Warning ?? Library.SelectionLabel.ReplaceLineEndings(" ") + " selected.";
        status.Classes.Set("warning", Library.Warning != null);
        ToolTip.SetTip(status, status.Text);
    }

    private void Mark(Card card)
    {
        bool selected = Library.Mode == AppAppearance.System && Library.Selected == card.Preview?.Current;
        card.Check.IsVisible = selected;
        card.Option.Classes.Set("chosen", selected);
        if (card.Sample != null) card.Sample.IsVisible = !appearance.HighContrast;
        AutomationProperties.SetHelpText(card.Option, (selected ? "Selected. " : "") +
            (card.Preview?.Current.Description ?? "Follow desktop colors and appearance."));
    }

    private void Add(PalettePreview? preview)
    {
        // Apply and preview are siblings so a preview never activates the card.
        var cell = new Grid { RowDefinitions = new("Auto,Auto,Auto"), ColumnDefinitions = new("*,Auto,Auto") };
        var option = new Button { Classes = { "preview" } };
        Grid.SetRowSpan(option, 3);
        Grid.SetColumnSpan(option, 3);
        cell.Children.Add(option);
        void Place(Control item, int row, int column, int span = 1)
        {
            Grid.SetRow(item, row);
            Grid.SetColumn(item, column);
            Grid.SetColumnSpan(item, span);
            item.IsHitTestVisible = item is Button;
            cell.Children.Add(item);
        }
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(13, 0, 5, 0) };
        var caption = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "secondary" },
            Margin = new Thickness(13, 2, 13, 11) };
        var check = new PathIcon { Data = IconData("CheckIcon"), Margin = new Thickness(8, 0, 12, 0) };
        var slot = new Border { Width = 36, Child = check };
        Place(slot, 1, 2);
        Button? toggle = null;
        ThemeSample? sample = null;
        if (preview == null)
        {
            var system = new WrapPanel { Margin = new Thickness(14, 13) };
            system.Children.Add(new PathIcon { Data = Geometry.Parse("M0,1H20V15H11V18H15V20H5V18H9V15H0Z M2,3V13H18V3Z") });
            name.Margin = new Thickness(0, 0, 10, 0);
            system.Children.Add(name);
            system.Children.Add(new TextBlock { Text = OperatingSystem.IsWindows() ?
                "Follow Windows colors and appearance." : "Follow desktop colors and appearance.",
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            Place(system, 1, 0, 2);
        }
        else
        {
            sample = new ThemeSample { Margin = new Thickness(12, 12, 12, 7), Height = 140 };
            Place(sample, 0, 0, 3);
            Place(name, 1, 0);
            Place(caption, 2, 0, 3);
            if (preview.Alternate != null)
            {
                toggle = new Button { Padding = new Thickness(8, 3), MinWidth = 75, MinHeight = 28 };
                Place(toggle, 1, 1);
            }
            else Place(new Border { Classes = { "card" }, Padding = new Thickness(6, 2),
                Child = new TextBlock { Text = preview.Current.Mode } }, 1, 1);
        }

        void Render()
        {
            var theme = preview?.Current;
            name.Text = theme?.Name.ReplaceLineEndings(" ") ?? "System Default";
            option.Tag = theme?.Id;
            var label = theme == null ? name.Text : $"{name.Text}, {theme.Mode}";
            AutomationProperties.SetName(option, label);
            caption.Text = theme?.Description.ReplaceLineEndings(" ");
            ToolTip.SetTip(option, string.IsNullOrEmpty(caption.Text) ? label : $"{label}\n{caption.Text}");
            if (theme == null) return;
            sample!.Show(theme);
            if (toggle == null) return;
            toggle.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { new PathIcon { Data = IconData(theme.Dark ? "MoonIcon" : "SunIcon") },
                    new TextBlock { Text = theme.Mode } }
            };
            ToolTip.SetTip(toggle, preview!.ToggleHelp);
            AutomationProperties.SetName(toggle, preview.ToggleHelp);
        }

        var card = new Card(cell, option, preview, toggle, check, sample, Render);
        option.Click += (_, _) => Choose(card);
        if (toggle != null) toggle.Click += (_, _) =>
        {
            preview!.Toggle();
            Render();
            Mark(card);
            if (preview.ChangesName) SortCards();
            Reveal(card);
        };
        Render();
        Cards.Add(card);
        choices.Children.Add(cell);
    }

    private static Geometry IconData(string name) => (Geometry)Application.Current!.Resources[name]!;

    private void SortCards()
    {
        Cards.Sort((a, b) => PalettePreview.Compare(a.Preview, b.Preview));
        // Set tab order explicitly so reordering never detaches the focused control.
        foreach (var (index, card) in Cards.Index())
        {
            card.Option.TabIndex = index * 2;
            if (card.Toggle != null) card.Toggle.TabIndex = index * 2 + 1;
        }
        manage.TabIndex = Cards.Count * 2;
        actions.Children[1].TabIndex = manage.TabIndex + 1;
        Reflow();
    }

    private void Reflow()
    {
        var width = viewport.Bounds.Width;
        DockPanel.SetDock(actions, width < Math.Max(470, FontSize * 34) ? Dock.Bottom : Dock.Right);
        var count = Math.Clamp((int)(width / Math.Max(300, FontSize * 20)), 1, 3);
        choices.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", count)));
        choices.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", 1 + (Cards.Count - 2 + count) / count)));
        Grid.SetColumnSpan(Cards[0].Root, count);
        for (int i = 1; i < Cards.Count; i++)
        {
            Grid.SetColumn(Cards[i].Root, (i - 1) % count);
            Grid.SetRow(Cards[i].Root, 1 + (i - 1) / count);
        }
        if (Cards.FirstOrDefault(c => c.Root.IsKeyboardFocusWithin) is { } focused) Reveal(focused);
    }

    private static void Reveal(Card card) => Dispatcher.UIThread.Post(() =>
    {
        if (card.Root.IsKeyboardFocusWithin) card.Root.BringIntoView();
    }, DispatcherPriority.Loaded);

    private void Choose(Card card)
    {
        if (card.Preview == null) Library.Switch(AppAppearance.System);
        else Library.Select(card.Preview.Current.Id);
        card.Option.Focus();
        Reveal(card);
    }

    private void Navigate(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
        int i = Cards.FindIndex(c => c.Option == e.Source);
        if (i < 0) return;
        int last = Cards.Count - 1;
        int next = e.Key switch
        {
            Key.Home => 0, Key.End => last, Key.Left => i - 1, Key.Right => i + 1,
            Key.Up => Math.Max(0, i - Columns),
            Key.Down when i == 0 => 1,
            Key.Down => (i - 1) / Columns == (last - 1) / Columns ? i : Math.Min(last, i + Columns),
            Key.Enter or Key.Space => i,
            _ => -1
        };
        if (next < 0 || next > last) return;
        e.Handled = true;
        Choose(Cards[next]);
    }
}
