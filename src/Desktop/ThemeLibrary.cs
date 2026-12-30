// SPDX-FileCopyrightText: 2026 JramJAM
// SPDX-License-Identifier: LicenseRef-MIT-Plus-Commons-Clause-1.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using Color = Avalonia.Media.Color;

namespace DupDetector;

internal enum AppAppearance { System, Light, Dark }

// A read-only view over a validated local copy, never an editable theme draft.
internal sealed class JamTheme(JsonObject theme)
{
    internal JamTheme(JsonElement element) : this(JsonObject.Create(element)!) { }
    internal static IReadOnlyList<string> Roles => ThemeFile.Roles;
    internal IEnumerable<Color> Swatches => ThemeFile.Swatches.Select(key => Avalonia.Media.Color.Parse(Swatch(key)));
    internal Color this[string role] => Avalonia.Media.Color.Parse(Color(role));

    internal string Id { get; } = theme["id"]!.GetValue<string>();
    internal string? PairedThemeId { get; } = theme["pairedThemeId"]?.GetValue<string>();
    internal string Name { get; } = theme["name"]!.GetValue<string>();
    internal string Description { get; } = theme["description"]?.GetValue<string>() ?? "";
    internal bool Dark { get; } = theme["appearance"]!.GetValue<string>() == "dark";
    internal string Mode => Dark ? "Dark" : "Light";
    internal double ScrimOpacity { get; } = double.Parse(theme["scrimOpacity"]?.ToString() ??
        "0.48", CultureInfo.InvariantCulture);
    internal string Swatch(string key) => theme["swatches"]![key]!.GetValue<string>();
    internal string Color(string role) => Swatch(theme["roles"]![role]!.GetValue<string>());
}

// Each open picker owns these previews. Only selecting a card changes the library.
internal sealed class PalettePreview(JamTheme current, JamTheme? alternate, int libraryIndex)
{
    private bool? appDark;
    private int LibraryIndex { get; } = libraryIndex;
    internal JamTheme Current => current;
    internal JamTheme? Alternate => alternate;
    internal bool ChangesName => alternate != null && current.Name != alternate.Name;
    internal string ToggleHelp => alternate == null ? "" :
        $"Preview {alternate.Name} ({alternate.Mode}). Select the card to apply it.";

    internal void Toggle()
    {
        if (alternate != null) (current, alternate) = (alternate, current);
    }

    // Repeated notifications in the same mode must leave a manual preview alone.
    internal bool FollowMode(bool dark)
    {
        if (appDark == dark) return false;
        appDark = dark;
        if (alternate == null || current.Dark == dark) return false;
        Toggle();
        return true;
    }

    internal bool HasOverride(bool dark) => appDark == dark && alternate != null && current.Dark != dark;

    // The System Default card has no preview. Equal names keep their library
    // order even after switching between partners with different names.
    internal static int Compare(PalettePreview? left, PalettePreview? right)
    {
        if (left == right) return 0;
        if (left == null) return -1;
        if (right == null) return 1;
        int byName = StringComparer.CurrentCultureIgnoreCase.Compare(left.Current.Name, right.Current.Name);
        return byName != 0 ? byName : left.LibraryIndex.CompareTo(right.LibraryIndex);
    }
}

internal sealed class ThemeLibrary
{
    internal const string DefaultName = "JAM Themes";
    internal static string DefaultPath => Path.Combine(
        Path.GetDirectoryName(typeof(ThemeLibrary).Assembly.Location)!, "assets", DefaultName + ".json");

    private readonly ThemeProfile? preference;
    private readonly Collection defaults, personal;
    private readonly Dictionary<string, (Collection Owner, JsonObject Record)> visible = new(StringComparer.OrdinalIgnoreCase);
    internal string CollectionPath => personal.Path;
    internal string InstalledPath => defaults.Path;
    internal bool HasSavedSelection { get; private set; }
    private string? preferenceWarning;
    private bool missingPreference;
    internal IReadOnlyList<JamTheme> Themes { get; private set; } = [];
    internal JamTheme? Selected { get; private set; }
    internal AppAppearance Mode { get; private set; }
    internal string? Warning => string.Join(" ", new[] { defaults.Error, personal.Error, preferenceWarning }
        .Where(message => message != null)) is { Length: > 0 } warning ? warning : null;
    internal string CurrentName => Selected?.Name ?? Mode switch
    {
        AppAppearance.Light => "Light mode",
        AppAppearance.Dark => "Dark mode",
        _ => "System Default"
    };
    // Capture the current display before Changed restyles any windows.
    // Library-only changes (such as imports) should not start a transition.
    internal event Action? AppearanceChanging;
    internal event Action? Changed;

    public static string DefaultDirectory
    {
        get
        {
            string? root = Environment.GetEnvironmentVariable(OperatingSystem.IsWindows()
                ? "LOCALAPPDATA" : "XDG_DATA_HOME");
            if (!Path.IsPathFullyQualified(root ?? "") && OperatingSystem.IsLinux() &&
                Environment.GetEnvironmentVariable("HOME") is { } home && Path.IsPathFullyQualified(home))
                root = Path.Combine(home, ".local", "share");
            if (!Path.IsPathFullyQualified(root ?? ""))
                root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                    Environment.SpecialFolderOption.DoNotVerify);
            return Path.IsPathFullyQualified(root!) ? Path.Combine(root!, "JAM Dup Detector") : "";
        }
    }

    // Only the view is combined. Each file keeps its own metadata and
    // optimistic write snapshot, even if the other file is unreadable.
    private sealed class Collection(string path)
    {
        internal string Path => path;
        internal ThemeProfile? File { get; private set; }
        internal JsonObject Document { get; private set; } = Empty();
        internal JsonArray Items => Document["themes"]!.AsArray();
        internal string? Error { get; private set; }
        private static JsonObject Empty() => new() { ["themes"] = new JsonArray() };

        internal void Read()
        {
            Error = null;
            Document = Empty();
            File = null;
            try
            {
                var store = new ThemeProfile(System.IO.Path.GetDirectoryName(path)!, System.IO.Path.GetFileName(path));
                var bytes = store.Load();
                File = store;
                if (bytes != null) Document = ThemeFile.Parse(bytes);
            }
            catch (Exception ex) when (FileError(ex))
            {
                Error = $"Cannot read {System.IO.Path.GetFileName(path)}. Repair the file and reopen Color themes.";
            }
        }

        internal void Save(JsonObject next, ThemeProfile? checkOwner = null)
        {
            if (Error != null || File == null) throw new IOException(Error);
            try
            {
                if (!File.TrySave(ThemeFile.Serialize(next), checkOwner))
                    throw new IOException("Themes changed in another window. Close and reopen Color themes.");
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException($"{System.IO.Path.GetFileName(path)} or its folder is read-only.", ex);
            }
            Document = next;
        }
    }

    public ThemeLibrary(string directory, string? defaultPath = null)
    {
        defaults = new Collection(defaultPath ?? DefaultPath);
        personal = new Collection(Path.Combine(directory, ThemeProfile.Personal));
        Reload();

        try
        {
            preference = new ThemeProfile(directory, ThemeProfile.Preference);
            if (preference.Load() is { } data)
            {
                string choice = JsonSerializer.Deserialize<string>(data) ?? throw new InvalidDataException();
                if (choice.StartsWith("theme:", StringComparison.Ordinal))
                {
                    Selected = Find(choice[6..]);
                    if (Selected == null) MissingSelection();
                }
                else Mode = choice switch
                {
                    "System" => AppAppearance.System,
                    "Light" => AppAppearance.Light,
                    "Dark" => AppAppearance.Dark,
                    _ => throw new InvalidDataException()
                };
                HasSavedSelection = true;
            }
        }
        catch (Exception ex) when (FileError(ex))
        {
            preference = null;
            preferenceWarning = "Cannot read the previous appearance. Using System Default.";
        }
    }

    internal void Reload()
    {
        defaults.Read();
        personal.Read();
        bool changed = Refresh();
        if (changed && Selected == null) MissingSelection();
        if (changed) AppearanceChanging?.Invoke();
        Changed?.Invoke();
    }

    private void MissingSelection()
    {
        Mode = AppAppearance.System;
        missingPreference = true;
        // Keep a recoverable preference while a damaged file may explain
        // the missing ID. A confirmed removal must not reactivate later.
        if (defaults.Error == null && personal.Error == null) SavePreference();
        preferenceWarning = "The selected color theme is unavailable. Using System Default." +
            (missingPreference && defaults.Error == null && personal.Error == null ? " Could not save System Default." : "");
    }

    internal string OwnerName(string id) => Path.GetFileName(visible[id].Owner.Path);

    private static bool FileError(Exception ex) => ex is IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or CryptographicException;

    private bool Refresh()
    {
        var active = Selected?.Id;
        var previous = active == null ? null : visible[active].Record;
        visible.Clear();
        foreach (var source in new[] { defaults, personal })
            foreach (var record in source.Items.OfType<JsonObject>())
                visible[record["id"]!.GetValue<string>()] = (source, record);
        Themes = visible.Values.Select(entry => new JamTheme(entry.Record)).ToArray();
        Selected = active == null ? null : Find(active);
        return active != null && (Selected == null || !JsonNode.DeepEquals(previous, visible[active].Record));
    }

    private JamTheme? Find(string id) => Themes.FirstOrDefault(theme =>
        string.Equals(theme.Id, id, StringComparison.OrdinalIgnoreCase));

    internal string SelectionLabel => Selected is { } active && Partner(active) != null
        ? $"{active.Name} ({active.Mode})" : CurrentName;

    internal IReadOnlyList<PalettePreview> CreatePreviews(bool dark, IEnumerable<PalettePreview?>? previous = null)
    {
        // Keep manual previews when adding or removing unrelated themes in this picker.
        var overrides = previous?.OfType<PalettePreview>().Where(p => p.HasOverride(dark))
            .Select(p => p.Current.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cards = new List<PalettePreview>();
        foreach (var (first, partner) in Groups())
        {
            var card = new PalettePreview(Themes[first], partner is int i ? Themes[i] : null, first);
            card.FollowMode(dark);
            if (card.Alternate != null && overrides?.Contains(card.Alternate.Id) == true) card.Toggle();
            cards.Add(card);
        }
        cards.Sort(PalettePreview.Compare);
        return cards;
    }

    private IEnumerable<(int First, int? Partner)> Groups()
    {
        var indices = Themes.Index().ToDictionary(t => t.Item.Id, t => t.Index, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Themes.Count; i++)
        {
            if (Themes[i].PairedThemeId is string id && indices.TryGetValue(id, out int other) &&
                Linked(Themes[i], Themes[other]))
            {
                if (i < other) yield return (i, other);
            }
            else yield return (i, null);
        }
    }

    private static bool Linked(JamTheme current, JamTheme other) =>
        current.Dark != other.Dark && string.Equals(other.PairedThemeId, current.Id, StringComparison.OrdinalIgnoreCase);

    internal JamTheme? Partner(JamTheme current) => current.PairedThemeId is string id &&
        Find(id) is { } other && Linked(current, other) ? other : null;

    internal void ToggleAppearance(bool dark, bool reset)
    {
        if (reset) Switch(AppAppearance.System);
        else if (Selected != null && Partner(Selected) is { } other) Choose(other, AppAppearance.System);
        else Switch(dark ? AppAppearance.Light : AppAppearance.Dark);
    }

    internal string ToggleHelp(bool dark)
    {
        string target = Selected != null && Partner(Selected) is { } partner ? $"{partner.Name} ({partner.Mode})" : dark ? "light mode" : "dark mode";
        return $"Click to switch to {target}. Right-click or Shift-click to restore System Default.";
    }

    internal void Switch(AppAppearance mode) => Choose(null, mode);

    internal void Select(string id)
    {
        if (Find(id) is JamTheme palette) Choose(palette, AppAppearance.System);
    }

    private void Choose(JamTheme? selected, AppAppearance mode, bool replaced = false)
    {
        bool changed = replaced || Selected != selected || Mode != mode;
        Selected = selected;
        Mode = mode;
        SavePreference();
        if (changed) AppearanceChanging?.Invoke();
        Changed?.Invoke();
    }

    private void SavePreference()
    {
        string choice = Selected == null ? Mode.ToString() : "theme:" + Selected.Id;
        try
        {
            if (preference?.TrySave(JsonSerializer.SerializeToUtf8Bytes(choice)) == true)
            {
                HasSavedSelection = true;
                missingPreference = false;
                preferenceWarning = null;
                return;
            }
        }
        catch (Exception ex) when (FileError(ex)) { }
        preferenceWarning = "Could not remember the appearance. It applies only to this session.";
    }

    // Import just the theme records. Collection-level metadata belongs to the
    // source collection, and must not conflict across independent sources.
    private static JsonArray ReadImport(string path) => ThemeFile.Read(path, allowSingle: true)["themes"]!.AsArray();

    internal string Import(string path)
    {
        try { return Add(ReadImport(path)); }
        catch (Exception ex) when (FileError(ex)) { return $"Could not add themes. {ex.Message}"; }
    }

    internal async Task<string> ImportAsync(string path)
    {
        try { return Add(await Task.Run(() => ReadImport(path))); }
        catch (Exception ex) when (FileError(ex)) { return $"Could not add themes. {ex.Message}"; }
    }

    private string Add(JsonArray incoming)
    {
        if (personal.Error != null) return personal.Error;
        if (incoming.Count == 0) return "This collection has no themes.";
        var next = personal.Document.DeepClone().AsObject();
        var items = next["themes"]!.AsArray();
        foreach (var item in incoming.OfType<JsonObject>())
        {
            string id = item["id"]!.GetValue<string>();
            if (visible.TryGetValue(id, out var existing) &&
                (existing.Owner == personal || JsonNode.DeepEquals(existing.Record, item))) continue;
            items.Add(item.DeepClone());
        }
        int added = items.Count - personal.Items.Count;
        int skipped = incoming.Count - added;
        if (added == 0) return $"Skipped {skipped}. All themes are already in your library.";
        if (missingPreference)
        {
            SavePreference();
            if (missingPreference) return "Could not save System Default. Reopen the app before importing.";
        }
        personal.Save(next);
        if (Refresh()) AppearanceChanging?.Invoke();
        Changed?.Invoke();
        return (added == 1 ? "Added 1 theme." : $"Added {added} themes.") +
            (skipped == 0 ? "" : $" Skipped {skipped} existing {(skipped == 1 ? "ID" : "IDs")}.");
    }

    internal string Remove(string id)
    {
        if (!visible.TryGetValue(id, out var entry)) return "Choose a theme in your library.";
        bool active = string.Equals(Selected?.Id, id, StringComparison.OrdinalIgnoreCase);
        var next = entry.Owner.Document.DeepClone().AsObject();
        next["themes"]!.AsArray().RemoveAt(entry.Owner.Items.IndexOf(entry.Record));
        try { entry.Owner.Save(next, entry.Owner == defaults ? personal.File : null); }
        catch (Exception ex) when (FileError(ex)) { return $"Could not remove theme. {ex.Message}"; }
        Refresh();
        if (active) Choose(null, AppAppearance.System, replaced: true);
        else Changed?.Invoke();
        return active ? "Theme removed. System Default selected." : "Theme removed.";
    }

    internal static bool CanUseName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 250 ||
            name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c))) return false;
        if (!OperatingSystem.IsWindows() && Encoding.UTF8.GetByteCount(name) > 250) return false;

        // Windows also reserves device names followed by an extension.
        string stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return !(stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "123456789¹²³".Contains(stem[3]));
    }

    internal static string DefaultFileName(string name) => CanUseName(name) ? name + ".json" : "theme.json";

    internal byte[] Export(string? id = null, bool linked = false)
    {
        IEnumerable<Collection> sources = [defaults, personal];
        IEnumerable<JsonObject> records = visible.Values.Select(entry => entry.Record);
        if (id != null)
        {
            var chosen = Find(id) ?? throw new InvalidDataException("Choose a theme in your library.");
            var first = visible[chosen.Id];
            if (linked)
            {
                var other = Partner(chosen) ?? throw new InvalidDataException("Choose a linked light and dark theme.");
                var second = visible[other.Id];
                records = chosen.Dark ? [second.Record, first.Record] : [first.Record, second.Record];
                if (first.Owner == second.Owner) sources = [first.Owner];
            }
            else
            {
                sources = [first.Owner];
                records = [first.Record];
            }
        }
        var copy = new JsonObject();
        foreach (var source in sources)
            foreach (var (key, value) in source.Document)
                if (key != "themes") copy[key] = value?.DeepClone();
        copy["themes"] = new JsonArray(records.Select(record => record.DeepClone()).ToArray());
        return ThemeFile.Serialize(copy);
    }
}
