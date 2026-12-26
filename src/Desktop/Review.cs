using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DupDetector.Core;

namespace DupDetector;

internal sealed partial class MainWindow
{
    private sealed class Choice
    {
        public MatchGroup Group { get; }
        public Photo Keeper { get; private set; }
        public HashSet<Photo> Targets { get; }
        public Choice(MatchGroup group, KeepRule rule)
        {
            Group = group;
            Keeper = group.Keeper(rule);
            Targets = group.Files.Where(p => p != Keeper).ToHashSet();
        }
        public void Protect(Photo file)
        {
            if (Targets.Remove(file)) Targets.Add(Keeper);
            Keeper = file;
        }
        public Plan Plan => new(Keeper, Targets.OrderBy(p => p.Path, StringComparer.Ordinal).ToArray());
    }

    private ScanResult? scan;
    private Choice[] choices = [];
    private KeepRule manualRule;
    private int selected, copyPage;
    private const int GroupPageSize = 8, FilePageSize = 24;

    private void ResetReview()
    {
        choices = [];
        selected = copyPage = 0;
        scan = null;
    }

    private Control Empty(string heading, string message)
    {
        var icon = new Image { Source = Logo.Source, Width = 92, Height = 92 };
        var help = Label(message, 15, false, "secondary");
        var title = Label(heading, 23, true);
        help.TextAlignment = title.TextAlignment = TextAlignment.Center;
        var panel = Down(14, icon, title, help);
        panel.MaxWidth = 510;
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        panel.VerticalAlignment = VerticalAlignment.Center;
        return Card(new ScrollViewer { Content = panel });
    }

    private Control Review()
    {
        if (choices.Length == 0)
        {
            if (Busy) return Empty("Scanning pictures", "Checking file sizes, content hashes and matching bytes.");
            if (scan != null) return Empty("No exact matches found",
                $"{scan.ImageCount:N0} images checked." + (scan.Issues.Count > 0 ? " See Activity for skipped files." : " You can choose another folder or change the scan scope."));
            return Empty("Find identical pictures", "Choose a folder and select Scan folder. You can review every match before moving any copies to Recovery.");
        }
        var choice = choices[selected];
        var group = choice.Group;
        var summary = Label("", 15, true);
        var action = CleanupAction();
        var move = Btn("Review moves", () => ConfirmSelection(action), true);
        var detail = Label("", 13, false, "secondary");
        var currentItem = Label("", 12, false, "secondary");
        void UpdateTotals()
        {
            int count = choices.Sum(x => x.Targets.Count);
            long bytes = choices.Sum(x => x.Targets.Count * x.Keeper.Bytes);
            int groups = choices.Count(x => x.Targets.Count > 0);
            summary.Text = $"{count:N0} selected   •   {Size(bytes)}";
            detail.Text = $"Across {groups:N0} of {choices.Length:N0} groups. " + (action.SelectedIndex == 1
                ? "Permanent deletion cannot be undone." : "Recovery uses the same disk space.");
            move.Content = action.SelectedIndex == 1 ? "Review deletions" : "Review moves";
            currentItem.Text = Description(choice);
            move.IsEnabled = count > 0;
        }
        var keepRule = Select(Rules, (int)manualRule, "Keep rule for all groups");
        keepRule.SelectionChanged += (_, _) => manualRule = (KeepRule)keepRule.SelectedIndex;
        var apply = Btn("Apply to all", () =>
        {
            choices = scan!.Groups.Select(g => new Choice(g, manualRule)).ToArray();
            Tell("All groups updated. Review the selections before moving.");
            Draw();
        });
        ToolTip.SetTip(apply, "Reset every group to this rule, including skipped groups");
        var heading = Cols("*,Auto,Auto,Auto", Label($"{choices.Length:N0} matching groups", 21, true),
            Label("Keep", 14, false, "secondary"), keepRule, apply);
        int start = selected / GroupPageSize * GroupPageSize;
        var list = Down(5);
        for (int i = start; i < Math.Min(start + GroupPageSize, choices.Length); i++)
        {
            int index = i;
            var item = choices[i];
            var name = Path.GetFileName(item.Keeper.Path);
            var text = Down(5, Single(name, 14, true),
                i == selected ? currentItem : Label(Description(item), 12, false, "secondary"));
            text.VerticalAlignment = VerticalAlignment.Center;
            var tile = Btn(name, () => { selected = index; copyPage = 0; Draw(); });
            tile.Classes.Add("group");
            tile.Classes.Set("current", i == selected);
            AutomationProperties.SetName(tile, $"Group {i + 1}, {name}, {Description(item)}");
            tile.Content = Cols("Auto,*", Thumbnail(item.Keeper, 58, 49), text);
            list.Children.Add(tile);
        }
        var sidebar = Card(Rows("*,Auto", new ScrollViewer { Content = list },
            Pager(start / GroupPageSize, choices.Length, GroupPageSize, n => { selected = n * GroupPageSize; copyPage = 0; Draw(); })), 8);
        var skip = Btn(choice.Targets.Count == 0 ? "Select extras" : "Skip group", () =>
        {
            if (choice.Targets.Count == 0) choice.Targets.UnionWith(group.Files.Where(f => f != choice.Keeper));
            else choice.Targets.Clear();
            Draw();
        });
        var top = Cols("*,Auto", Down(3,
            Label($"Group {selected + 1:N0}   ·   {group.Files.Count:N0} identical files", 18, true),
            Label($"{Size(choice.Keeper.Bytes)} each   •   Pick a keeper and select any extra copies.", 13, false, "secondary")), skip);
        var cards = Down(9);
        foreach (var file in group.Files.Skip(copyPage * FilePageSize).Take(FilePageSize))
        {
            bool keeper = file == choice.Keeper;
            var name = Path.GetFileName(file.Path);
            var path = Relative(file.Path);
            var caption = Single(name, 15, true);
            ToolTip.SetTip(caption, file.Path);
            var info = Down(4, caption, Label(path, 13, false, "secondary"),
                Label($"Modified {file.ModifiedUtc.ToLocalTime():g}", 13, false, "secondary"));
            info.VerticalAlignment = VerticalAlignment.Center;
            Control option;
            if (keeper) option = Label("✓  Keeping", 14, true, "highlight");
            else
            {
                var protect = Btn("Keep this", () => { choice.Protect(file); Draw(); });
                AutomationProperties.SetName(protect, $"Keep {path}");
                var check = new CheckBox { Content = "Select", IsChecked = choice.Targets.Contains(file) };
                AutomationProperties.SetName(check, $"Select extra copy {path}");
                check.IsCheckedChanged += (_, _) =>
                {
                    if (check.IsChecked == true) choice.Targets.Add(file); else choice.Targets.Remove(file);
                    skip.Content = choice.Targets.Count == 0 ? "Select extras" : "Skip group";
                    UpdateTotals();
                };
                option = Down(1, protect, check);
            }
            option.VerticalAlignment = VerticalAlignment.Center;
            var tile = Card(Cols("Auto,*,Auto", Thumbnail(file, 104, 78), info, option), 12);
            tile.Classes.Set("chosen", keeper);
            cards.Children.Add(tile);
        }
        action.SelectionChanged += (_, _) => UpdateTotals();
        UpdateTotals();
        var copies = Rows("Auto,*,Auto", top, new ScrollViewer { Content = cards },
            Pager(copyPage, group.Files.Count, FilePageSize, n => { copyPage = n; Draw(); }));
        var footer = Card(Cols("*,Auto,Auto", Down(2, summary, detail), action, move), 13);
        return Rows("Auto,*,Auto", heading, Cols("2*,5*", sidebar, copies), footer);
    }

    private static string Description(Choice c) => c.Targets.Count == 0 ? $"{c.Group.Files.Count} copies  ·  Skipped" :
        $"{c.Group.Files.Count} copies  ·  {Size(c.Keeper.Bytes * c.Targets.Count)} selected";

    private static Control Pager(int page, int count, int size, Action<int> go)
    {
        int pages = (count + size - 1) / size;
        var prev = Btn("‹", () => go(page - 1));
        var next = Btn("›", () => go(page + 1));
        AutomationProperties.SetName(prev, "Previous page");
        AutomationProperties.SetName(next, "Next page");
        prev.IsEnabled = page > 0;
        next.IsEnabled = page < pages - 1;
        var bar = Across(8, prev, Label($"{page + 1} / {pages}"), next);
        bar.HorizontalAlignment = HorizontalAlignment.Center;
        bar.IsVisible = pages > 1;
        return bar;
    }

    private async void ConfirmSelection(ComboBox action)
    {
        bool permanent = action.SelectedIndex == 1;
        var plans = choices.Where(c => c.Targets.Count > 0).Select(c => c.Plan).ToArray();
        int count = plans.Sum(p => p.Targets.Count);
        long bytes = plans.Sum(p => p.Keeper.Bytes * p.Targets.Count);
        if (count == 0 || Busy) return;
        string verb = permanent ? "DELETE" : "MOVE";
        var lines = plans.Select(p => $"KEEP    {Relative(p.Keeper.Path)}\n" +
            string.Join("\n", p.Targets.Select(f => $"{verb}    {Relative(f.Path)}"))).ToArray();
        if (permanent)
        {
            string scope = $"Manual selection • {count:N0} files ({Size(bytes)}) in {plans.Length:N0} groups";
            bool approved = await Dialog("Review permanent deletions",
                scope + ". Only files marked DELETE will be permanently deleted. Unlisted files stay in place.",
                [root, ..lines], "Continue") && await ConfirmDeletion(scope, "Run once • Keep the copies marked KEEP.", Subfolders.IsChecked == true);
            action.SelectedIndex = 0;
            if (!approved) return;
        }
        else if (!await Dialog("Review moves",
            $"Move {count:N0} files ({Size(bytes)}) from {plans.Length:N0} groups to Recovery? Unlisted files stay in place. You can restore moved files from this folder.",
            lines, "Move to Recovery")) return;
        Run(async token =>
        {
            Tell("Rechecking selected files…");
            await StopPreviews();
            ResetReview();
            var result = await Task.Run(() => ApplySelection(plans, permanent, token));
            Log(Outcome(result, permanent ? "Permanently deleted" : "Moved to Recovery"), result.Issues);
        });
    }

    private ChangeResult ApplySelection(Plan[] plans, bool permanent, CancellationToken token) =>
        permanent ? Engine.DeletePermanently(root, plans, Reporter(token), token)
                  : Engine.Move(root, plans, Reporter(token), token);

    private static string Outcome(ChangeResult result, string verb) =>
        $"{(result.Cancelled ? "Stopped. " : "")}{verb}   •   {result.Count:N0} files   •   {Size(result.Bytes)}";
}
