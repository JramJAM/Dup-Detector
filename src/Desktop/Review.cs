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
        public string Reason { get; private set; }
        public bool NeedsReview { get; }
        public SelectionSettings Settings { get; }
        public Choice(MatchGroup group, SelectionSettings settings)
        {
            Group = group;
            Settings = settings;
            Keeper = group.Keeper(settings.Rule, settings.Preference);
            Reason = group.Explain(settings.Rule, settings.Preference);
            NeedsReview = settings.NeedsReview(group);
            Targets = NeedsReview ? [] : settings.Extras(group, Keeper).ToHashSet();
        }
        public void Protect(Photo file)
        {
            if (Targets.Remove(file)) Targets.Add(Keeper);
            Keeper = file;
            Reason = "You chose this copy.";
        }
        public Plan Plan => Group.CreatePlan(Keeper, Targets.OrderBy(p => p.Path, StringComparer.Ordinal).ToArray());
    }

    private static Choice[] MakeChoices(ScanResult result, SelectionSettings settings, CancellationToken token) =>
        result.Groups.Select(group =>
        {
            token.ThrowIfCancellationRequested();
            return new Choice(group, settings);
        }).ToArray();

    private ScanResult? scan;
    private Choice[] choices = [];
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
            if (Busy) return Empty("Scanning pictures", VisualMode ? "Comparing picture detail, color and resolution." : "Checking file sizes, content hashes and matching bytes.");
            if (scan != null) return Empty(VisualMode ? "No matching pictures found" : "No exact matches found",
                $"{scan.ImageCount:N0} images checked." + (scan.Issues.Count > 0 ? " See Activity for skipped files." : " You can choose another folder or change the scan scope."));
            return VisualMode
                ? Empty("Find different versions", "Compare formats, sizes and compression levels. After scanning, choose a preferred format or keep the best estimated quality. Check visual matches before cleanup.")
                : Empty("Find identical files", "Choose a folder and select Scan folder. To include resized or recompressed pictures, switch Exact files to Visual matches.");
        }
        var choice = choices[selected];
        var group = choice.Group;
        var summary = Label("", 15, true);
        var action = CleanupAction();
        var move = Btn("Review moves", () => ConfirmSelection(action), true);
        var detail = Label("", 13, false, "secondary");
        var currentItem = Label("", 12, false, "secondary");
        var (keepRule, format, worst) = Options(false);
        void UpdateTotals()
        {
            bool pending = choice.Settings != ManualSettings;
            detail.Classes.Set("warning", action.SelectedIndex == 1 || pending);
            int count = choices.Sum(x => x.Targets.Count);
            long bytes = choices.Sum(x => x.Targets.Sum(f => f.Bytes));
            int groups = choices.Count(x => x.Targets.Count > 0);
            summary.Text = $"{count:N0} selected   •   {Size(bytes)}";
            detail.Text = pending ? "Choose Apply to all before cleanup, or return to the previous settings." :
                (choices.Length > 1 ? $"{groups:N0} of {choices.Length:N0} groups selected. " : "") + (action.SelectedIndex == 1
                ? "Permanent deletion cannot be undone." : "Recovery uses the same disk space.");
            move.Content = action.SelectedIndex == 1 ? "Review deletions" : "Review moves";
            currentItem.Text = Description(choice);
            move.IsEnabled = count > 0 && !pending;
        }
        keepRule.SelectionChanged += (_, _) => UpdateTotals();
        format.SelectionChanged += (_, _) => UpdateTotals();
        worst.IsCheckedChanged += (_, _) => UpdateTotals();
        var apply = Btn("Apply to all", () =>
        {
            var settings = ManualSettings;
            Run(async token =>
            {
                var updated = await Task.Run(() => MakeChoices(scan!, settings, token), token);
                choices = updated;
                Tell(VisualMode ? "Selections updated. Check the estimates. Uncertain groups start unchecked." :
                    "All groups updated. Review the selections before cleanup.");
            });
        });
        ToolTip.SetTip(apply, "Reset every group to this rule, including skipped groups");
        var heading = VisualMode
            ? Cols("*,Auto,Auto,Auto,Auto,Auto,Auto", Label(choices.Length == 1 ? "1 group" : $"{choices.Length:N0} groups", 19, true),
                Label("Prefer"), format, Label("Keep"), keepRule, worst, apply)
            : Cols("*,Auto,Auto,Auto", Label(choices.Length == 1 ? "1 matching group" : $"{choices.Length:N0} matching groups", 21, true),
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
        string selectExtras = choice.Settings.One ? "Select worst" : "Select extras";
        var skip = Btn(choice.Targets.Count == 0 ? selectExtras : "Skip group", () =>
        {
            if (choice.Targets.Count == 0) choice.Targets.UnionWith(choice.Settings.Extras(group, choice.Keeper));
            else choice.Targets.Clear();
            Draw();
        });
        string kind = group.Visual ? "Visual match" : "Exact match";
        var top = Cols("*,Auto", Down(3,
            Label($"Group {selected + 1:N0}   ·   {kind}   ·   {group.Files.Count:N0} files", 18, true),
            Label((choice.NeedsReview ? "Review only. " : "") + choice.Reason, 13, false, "secondary")),
            group.Visual ? Across(8, Btn("Compare", () => CompareVersions(choice)), skip) : skip);
        var cards = Down(9);
        foreach (var file in group.Files.Skip(copyPage * FilePageSize).Take(FilePageSize))
        {
            bool keeper = file == choice.Keeper;
            var name = Path.GetFileName(file.Path);
            var path = Relative(file.Path);
            var caption = Single(name, 15, true);
            ToolTip.SetTip(caption, file.Path);
            var info = Down(3, caption, Label(Path.GetDirectoryName(path) is { Length: > 0 } folder
                ? folder : "Selected folder", 13, false, "secondary"));
            if (file.Info is { } picture)
                info.Children.Add(Label(picture.Description, 13, false, "highlight"));
            info.Children.Add(Label($"{Size(file.Bytes)}   ·   Modified {file.ModifiedUtc.ToLocalTime():g}", 13, false, "secondary"));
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
                    skip.Content = choice.Targets.Count == 0 ? selectExtras : "Skip group";
                    UpdateTotals();
                };
                option = Down(1, protect, check);
            }
            option.VerticalAlignment = VerticalAlignment.Center;
            var tile = Card(Cols("Auto,*,Auto", Thumbnail(file, 110, 80), info, option), 10);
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

    private static string Description(Choice c) =>
        (c.Group.Visual ? "Visual" : "Exact") + $"   ·   {c.Group.Files.Count} files   ·   " +
        (c.Targets.Count > 0 ? Size(c.Targets.Sum(p => p.Bytes)) : c.NeedsReview ? "Review only" : "Skipped");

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
        var chosen = choices.Where(c => c.Targets.Count > 0).ToArray();
        var plans = chosen.Select(c => c.Plan).ToArray();
        int count = plans.Sum(p => p.Targets.Count);
        long bytes = plans.Sum(p => p.Targets.Sum(f => f.Bytes));
        if (count == 0 || Busy) return;
        string verb = permanent ? "DELETE" : "MOVE";
        var lines = plans.Select((p, i) => (chosen[i].Group.Visual ? "Visual match" : "Exact match") +
            $"   ·   {chosen[i].Reason}\nKEEP    {Relative(p.Keeper.Path)}\n" +
            string.Join("\n", p.Targets.Select(f => $"{verb}    {Relative(f.Path)}"))).ToArray();
        string risk = chosen.Any(c => c.Group.Visual) ? " " + VisualWarning : "";
        if (permanent)
        {
            string scope = $"Manual selection • {FileCount(count)} ({Size(bytes)}) in {GroupCount(plans.Length)}." + risk;
            bool approved = await Dialog("Review permanent deletions",
                scope + " Only files marked DELETE will be permanently deleted. Unlisted files stay in place.",
                [root, ..lines], "Continue") && await ConfirmDeletion(scope, "Run once • Keep the copies marked KEEP.", Subfolders.IsChecked == true);
            action.SelectedIndex = 0;
            if (!approved) return;
        }
        else if (!await Dialog("Review moves",
            $"Move {FileCount(count)} ({Size(bytes)}) from {GroupCount(plans.Length)} to Recovery? Unlisted files stay in place." + risk,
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

    private static string FileCount(long n) => n == 1 ? "1 file" : $"{n:N0} files";
    private static string GroupCount(int n) => n == 1 ? "1 group" : $"{n:N0} groups";
    private static string Outcome(ChangeResult result, string verb) =>
        $"{(result.Cancelled ? "Stopped. " : "")}{verb}   •   {FileCount(result.Count)}   •   {Size(result.Bytes)}";
}
