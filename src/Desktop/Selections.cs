using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using DupDetector.Core;

namespace DupDetector;

internal sealed partial class MainWindow
{
    private sealed record SelectionSettings(KeepRule Rule, int Format = 0, bool WorstOnly = false)
    {
        public string? Preference => Preferred(Format);
        public bool One => WorstOnly && Rule == KeepRule.BestQuality;

        public bool NeedsReview(MatchGroup group) => group.ReviewOnly ||
            (Rule == KeepRule.BestQuality && group.QualityUncertain(Preference, One));

        public string Summary => $"Keep • {Rules[(int)Rule]}" +
            (Preference != null ? $"\nPrefer {Preference} when available, even over higher quality." : "") +
            (One ? "\nSelect only the worst remaining copy per group on each scan." : "");

        public Photo[] Extras(MatchGroup group, Photo keeper) => One
            ? [group.WorstExtra(keeper)] : group.Files.Where(f => f != keeper).ToArray();
    }

    private SelectionSettings exactReview = new(KeepRule.Oldest), exactAuto = new(KeepRule.Oldest);
    private SelectionSettings visualReview = new(KeepRule.BestQuality), visualAuto = new(KeepRule.BestQuality);
    private SelectionSettings ManualSettings => VisualMode ? visualReview : exactReview;

    private (ComboBox rule, ComboBox format, CheckBox worst) Options(bool automatic)
    {
        bool visual = VisualMode;
        var currentSettings = automatic ? (visual ? visualAuto : exactAuto) : ManualSettings;
        var rule = Select(visual ? Rules : Rules[..3], (int)currentSettings.Rule, "Keep rule");
        rule.MinWidth = 158;
        var format = Select(Formats, currentSettings.Format, "Preferred format, overrides keep rule");
        format.MinWidth = 125;
        ToolTip.SetTip(format, "Prefer this format first, even over a higher-quality version. No conversion.");
        var worst = new CheckBox
        {
            Content = "Worst only", IsChecked = currentSettings.One,
            IsEnabled = currentSettings.Rule == KeepRule.BestQuality, VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(worst, "With Best quality, select only the lowest-ranked extra in each group on each scan.");
        void Change()
        {
            if (rule.SelectedIndex < 0 || format.SelectedIndex < 0) return;
            var selectedRule = (KeepRule)rule.SelectedIndex;
            worst.IsEnabled = selectedRule == KeepRule.BestQuality;
            if (!worst.IsEnabled) worst.IsChecked = false;
            var settings = new SelectionSettings(selectedRule, format.SelectedIndex, worst.IsChecked == true);
            if (automatic)
            {
                if (visual) visualAuto = settings; else exactAuto = settings;
            }
            else
            {
                if (visual) visualReview = settings; else exactReview = settings;
                Tell("Choose Apply to all to update the groups. A preferred format takes priority over the keep rule.");
            }
        }
        rule.SelectionChanged += (_, _) => Change();
        format.SelectionChanged += (_, _) => Change();
        worst.IsCheckedChanged += (_, _) => Change();
        return (rule, format, worst);
    }
}
