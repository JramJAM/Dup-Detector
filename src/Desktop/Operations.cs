using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using DupDetector.Core;

namespace DupDetector;

internal sealed partial class MainWindow
{
    private int frequency;
    private static readonly string[] Frequencies = ["Run once", "Every minute", "Every 5 minutes", "Every 15 minutes", "Every hour"];
    private static readonly int[] Minutes = [0, 1, 5, 15, 60];
    private IReadOnlyList<SavedPhoto> rescued = [];
    private HashSet<SavedPhoto> toRestore = [];
    private int recoveryPage;
    private string autoSummary = "No automatic runs this session.";
    private TextBlock? autoTotals;
    internal TimeSpan? TestInterval { get; set; }

    private Control Automatic()
    {
        var (rule, format, worst) = Options(true);
        var repeat = Select(Frequencies, frequency, "How often to scan");
        repeat.SelectionChanged += (_, _) => frequency = repeat.SelectedIndex;
        var action = CleanupAction();
        var actionHint = Label("Keep moved files available for restore.", 13, false, "secondary");
        var start = Btn("Start automatic cleanup", () => StartAuto(action), true);
        action.SelectionChanged += (_, _) =>
        {
            bool delete = action.SelectedIndex == 1;
            actionHint.Classes.Set("warning", delete);
            actionHint.Text = delete ? "Permanent loss. No Recovery or trash." : "Keep moved files available for restore.";
            start.Content = delete ? "Review automatic deletion" : "Start automatic cleanup";
        };
        start.IsEnabled = root.Length > 0;
        autoTotals = Label(autoSummary, 14, true, "highlight");
        var content = Down(10,
            Label("Automatic cleanup", 23, true),
            Label(VisualMode ? "Visual matches are estimates. This runs a fresh scan, skips uncertain groups and ignores manual choices." :
                "Each scan protects one copy of every exact match. Your action applies to all other copies, including groups skipped during review.", 14));
        if (VisualMode)
            content.Children.Add(Card(Cols("*,Auto", Down(3, Label("Preferred format", 15, true),
                Label("Takes priority over quality when available. No conversion.", 13, false, "secondary")), format), 12));
        content.Children.Add(Card(Cols("*,Auto", Down(3, Label("Keep one copy", 15, true),
            Label(VisualMode ? "Worst only selects one extra per group on each pass." :
                "If two copies tie, the first full path in character order wins.", 13, false, "secondary")),
            VisualMode ? Across(10, worst, rule) : rule), 12));
        content.Children.Add(Down(10,
            Card(Cols("*,Auto", Down(3, Label("Schedule", 15, true),
                Label("Repeats start after the previous scan finishes.", 13, false, "secondary")), repeat), 12),
            Card(Cols("*,Auto", Down(3, Label("Extra copies", 15, true), actionHint), action), 12),
            Label("Starts after confirmation. Stop or close the app to end the schedule.", 14, false, "secondary"),
            start, autoTotals));
        content.MaxWidth = 760;
        content.Margin = new Thickness(12, 10);
        return Card(new ScrollViewer { Content = content });
    }

    private async void StartAuto(ComboBox action)
    {
        if (Busy || root.Length == 0) return;
        bool permanent = action.SelectedIndex == 1;
        bool deep = Subfolders.IsChecked == true;
        int interval = Minutes[frequency];
        bool visual = VisualMode;
        var settings = visual ? visualAuto : exactAuto;
        string mode = visual ? "Visual and exact matches" : "Exact matches only";
        string schedule = Frequencies[frequency] + (interval == 0 ? "" : " until stopped, including future matches.");
        string scope = $"Automatic • {mode}\n{settings.Summary}";
        Action verifyFolder;
        try { verifyFolder = Engine.PinFolder(root); }
        catch (Exception)
        {
            action.SelectedIndex = 0;
            Log("Cannot verify the selected folder. Check its permissions and choose it again.");
            return;
        }
        if (visual && !await Dialog("Allow automatic visual matching?",
            VisualWarning + " This can remove a different version without individual review. Uncertain groups will be skipped.",
            [root, deep ? "Including subfolders" : "This folder only", scope, schedule,
             permanent ? "Permanently delete selected extras." : "Move selected extras to Recovery."],
            "Allow this run", acceptVisual: true))
        {
            action.SelectedIndex = 0;
            return;
        }
        if (permanent)
        {
            scope += "\nPermanently delete the selected extras.";
            bool approved = await Dialog("Review automatic deletion",
                "This ignores all manual choices and skipped groups. Once confirmed, each scan permanently deletes extra copies without further prompts.",
                [root, deep ? "Including subfolders" : "This folder only", scope, schedule], "Continue")
                && await ConfirmDeletion(scope, schedule, deep);
            if (!approved) { action.SelectedIndex = 0; return; }
        }
        else if (!await Dialog("Start automatic cleanup?",
            "Selected extras will move to Recovery without further prompts. This ignores your manual choices. Stop cancels pending work.",
            [root, deep ? "Including subfolders" : "This folder only", scope,
             schedule, "Recovery keeps files on the same drive until you restore or manage them yourself."],
            "Start now")) return;
        Run(async token =>
        {
            ResetReview();
            autoTotals!.Text = permanent ? "Permanent deletion is running." : "Automatic cleanup is running.";
            await StopPreviews();
            int cycle = 0;
            long total = 0, bytes = 0;
            string outcome = permanent ? "permanently deleted" : "moved to Recovery";
            do
            {
                cycle++;
                Tell($"Automatic scan {cycle:N0} running…");
                var result = await Task.Run(() =>
                {
                    verifyFolder();
                    var found = Engine.Scan(root, deep, Reporter(token), token, visual);
                    var plans = new List<Plan>();
                    foreach (var g in found.Groups)
                    {
                        token.ThrowIfCancellationRequested();
                        if (settings.NeedsReview(g)) continue;
                        var keeper = g.Keeper(settings.Rule, settings.Preference);
                        plans.Add(g.CreatePlan(keeper, settings.Extras(g, keeper), automatic: true));
                    }
                    verifyFolder();
                    var changed = ApplySelection(plans.ToArray(), permanent, token);
                    return (found, changed, pending: found.Groups.Count - plans.Count);
                });
                var (found, changed, pending) = result;
                total += changed.Count;
                bytes += changed.Bytes;
                string skipped = pending > 0 ? $"   •   {pending:N0} skipped. Scan in Review to inspect." : "";
                autoSummary = $"Scans completed • {cycle:N0}   ·   {FileCount(total)} {outcome}   ·   {Size(bytes)} total" + skipped;
                autoTotals.Text = autoSummary;
                Log($"Scan {cycle:N0}   •   {found.ImageCount:N0} images   •   {Outcome(changed, permanent ? "Permanently deleted" : "Moved")}" + skipped,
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
