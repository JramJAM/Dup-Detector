using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using DupDetector.Core;

namespace DupDetector;

internal sealed partial class MainWindow
{
    private KeepRule autoRule;
    private int frequency;
    private static readonly string[] Frequencies = ["Run once", "Every minute", "Every 5 minutes", "Every 15 minutes", "Every hour"];
    private static readonly int[] Minutes = [0, 1, 5, 15, 60];
    private IReadOnlyList<SavedPhoto> rescued = [];
    private HashSet<SavedPhoto> toRestore = [];
    private int recoveryPage;
    private string autoSummary = "No automatic runs this session.";
    private TextBlock? autoTotals;
    internal TimeSpan? TestInterval { get; init; }

    private Control Automatic()
    {
        var rule = Select(Rules, (int)autoRule, "Automatic keep rule");
        rule.SelectionChanged += (_, _) => autoRule = (KeepRule)rule.SelectedIndex;
        var repeat = Select(Frequencies, frequency, "How often to scan");
        repeat.SelectionChanged += (_, _) => frequency = repeat.SelectedIndex;
        var start = Btn("Start automatic cleanup", StartAuto, true);
        start.IsEnabled = root.Length > 0;
        autoTotals = Label(autoSummary, 14, true, "highlight");
        var content = Down(18,
            Label("Automatic cleanup", 24, true),
            Label("Each scan protects one copy of every exact match and moves the others to Recovery. Manual selections and skipped groups do not apply.", 15),
            Card(Cols("*,Auto", Down(3, Label("Keep one copy", 15, true),
                Label("If two copies tie, the first full path in character order wins.", 13, false, "secondary")), rule)),
            Card(Cols("*,Auto", Down(3, Label("Schedule", 15, true),
                Label("Repeats start after the previous scan finishes.", 13, false, "secondary")), repeat)),
            Label("Starts immediately after confirmation. Use Stop at any time. Closing the app ends the schedule. Nothing runs at sign-in.", 14, false, "secondary"),
            start, autoTotals);
        content.MaxWidth = 705;
        content.Margin = new Thickness(12, 18);
        return Card(new ScrollViewer { Content = content });
    }

    private async void StartAuto()
    {
        if (Busy || root.Length == 0) return;
        bool deep = Subfolders.IsChecked == true;
        int interval = Minutes[frequency];
        var rule = autoRule;
        if (!await Dialog("Start automatic cleanup?",
            "All extra copies of exact matches will move to Recovery without further prompts. This ignores your manual choices. Stop cancels pending work.",
            [root, deep ? "Including subfolders" : "This folder only", $"Keep • {Rules[(int)rule]}",
             Frequencies[frequency], "Recovery keeps files on the same drive until you restore or manage them yourself."],
            "Start now")) return;
        Run(async token =>
        {
            ResetReview();
            autoTotals!.Text = "Automatic cleanup is running.";
            await StopPreviews();
            int cycle = 0;
            long moved = 0, bytes = 0;
            do
            {
                cycle++;
                Tell($"Automatic scan {cycle:N0} running…");
                var result = await Task.Run(() =>
                {
                    var found = Engine.Scan(root, deep, Reporter(token), token);
                    var plans = found.Groups.Select(g =>
                    {
                        var keeper = g.Keeper(rule);
                        return new Plan(keeper, g.Files.Where(f => f != keeper).ToArray());
                    }).ToArray();
                    var changed = Engine.Move(root, plans, Reporter(token), token);
                    return (found, changed);
                });
                var (found, changed) = result;
                moved += changed.Count;
                bytes += changed.Bytes;
                autoSummary = $"{cycle:N0} scan(s)   •   {moved:N0} files moved to Recovery   •   {Size(bytes)} total";
                autoTotals.Text = autoSummary;
                Log($"Scan {cycle:N0}   •   {found.ImageCount:N0} images   •   {Outcome(changed, "Moved")}",
                    [..found.Issues, ..changed.Issues]);
                if (interval == 0 || token.IsCancellationRequested) break;
                var delay = TestInterval ?? TimeSpan.FromMinutes(interval);
                Tell($"{lastStatus}   •   Next scan at {DateTime.Now.Add(delay):T}");
                await Task.Delay(delay, token);
            } while (!token.IsCancellationRequested);
        });
    }

    private void LoadRecovery() => Run(async token =>
    {
        Tell("Checking Recovery…");
        await RefreshRecovery(token, true);
    });

    private async Task RefreshRecovery(CancellationToken token, bool report)
    {
        rescued = [];
        toRestore.Clear();
        recoveryPage = 0;
        var result = await Task.Run(() => Engine.ListRecovery(root, token));
        rescued = result.Items;
        if (report || result.Issues.Count > 0)
            Log($"{rescued.Count:N0} files in Recovery   •   {Size(rescued.Sum(p => p.Bytes))}", result.Issues);
    }

    private Control Recovery()
    {
        if (rescued.Count == 0) return Empty("Recovery", root.Length == 0
            ? "Choose the folder you originally scanned to find moved copies."
            : "No recoverable pictures found here. Select the same folder you used for cleanup. Check Activity for any issues.");
        var all = Btn(toRestore.Count == rescued.Count ? "Clear selection" : "Select all", () =>
        {
            toRestore = toRestore.Count == rescued.Count ? [] : rescued.ToHashSet();
            Draw();
        });
        var restore = Btn("Restore selected", Restore, true);
        var count = Label("", 15, true);
        void Update()
        {
            restore.IsEnabled = toRestore.Count > 0;
            count.Text = $"{toRestore.Count:N0} selected   •   {Size(toRestore.Sum(p => p.Bytes))}";
            all.Content = toRestore.Count == rescued.Count ? "Clear selection" : "Select all";
        }
        var entries = Down(7);
        foreach (var item in rescued.Skip(recoveryPage * FilePageSize).Take(FilePageSize))
        {
            var select = new CheckBox { IsChecked = toRestore.Contains(item), VerticalAlignment = VerticalAlignment.Center };
            Avalonia.Automation.AutomationProperties.SetName(select, Relative(item.OriginalPath));
            select.IsCheckedChanged += (_, _) =>
            {
                if (select.IsChecked == true) toRestore.Add(item); else toRestore.Remove(item);
                Update();
            };
            var entry = Card(Cols("Auto,*,Auto", select,
                Down(3, Label(Relative(item.OriginalPath), 15, true), Single(Relative(item.Path), 12, false, "secondary")),
                Label(Size(item.Bytes))), 12);
            entries.Children.Add(entry);
        }
        Update();
        return Rows("Auto,*,Auto,Auto",
            Cols("*,Auto", Down(3, Label($"Recovery   ·   {rescued.Count:N0} files", 21, true),
                Label("Restore to original locations. Existing files are never overwritten.", 14, false, "secondary")), all),
            new ScrollViewer { Content = entries },
            Pager(recoveryPage, rescued.Count, FilePageSize, n => { recoveryPage = n; Draw(); }),
            Card(Cols("*,Auto", count, restore)));
    }

    private void Restore()
    {
        var items = toRestore.ToArray();
        Run(async token =>
        {
            ResetReview();
            var result = await Task.Run(() => Engine.Restore(root, items, Reporter(token), token));
            Log(Outcome(result, "Restored"), result.Issues);
            await RefreshRecovery(token, false);
        });
    }
}
