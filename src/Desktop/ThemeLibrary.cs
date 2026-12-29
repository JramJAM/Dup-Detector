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
    internal static string DefaultPath
    {
        get
        {
            string asset = Path.Combine("assets", DefaultName + ".json");
            string package = Path.Combine(AppContext.BaseDirectory, "app", asset);
            return File.Exists(package) ? package : Path.Combine(AppContext.BaseDirectory, asset);
        }
    }

    private readonly ThemeProfile? collection, preference;
    internal string? CollectionPath => collection?.FilePath;
    internal bool HasSavedSelection { get; private set; }
    private JsonObject document = new() { ["themes"] = new JsonArray() };
    private string? unavailable, preferenceWarning, defaultsWarning;
    internal IReadOnlyList<JamTheme> Themes { get; private set; } = [];
    internal JamTheme? Selected { get; private set; }
    internal AppAppearance Mode { get; private set; }
    internal string? Warning => unavailable ?? preferenceWarning ?? defaultsWarning;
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

    public ThemeLibrary(string directory)
    {
        bool firstRun = false;
        try
        {
            collection = new ThemeProfile(directory, ThemeProfile.Collection);
            if (collection.Load() is { } bytes)
                document = ThemeFile.Parse(bytes);
            else
                firstRun = true;
        }
        catch (Exception ex) when (FileError(ex))
        {
            unavailable = $"Cannot read saved color themes. Check {ThemeProfile.Collection} in the settings folder and restart.";
        }

        if (unavailable == null)
        {
            try { LoadDefaults(firstRun); }
            catch (Exception ex) when (FileError(ex))
            {
                defaultsWarning = $"Cannot load {DefaultName}.json. Check the app's assets folder.";
            }
            // A versioned library is the migration marker. Never initialize from
            // appearance.dat, even if it contains copies of the bundled IDs.
            if (firstRun && defaultsWarning == null)
            {
                try
                {
                    if (!collection!.TrySave(ThemeFile.Serialize(document)))
                    {
                        // Another launch won the race to create the initial copy.
                        document = ThemeFile.Parse(collection.Load() ?? throw new IOException());
                        firstRun = false;
                    }
                }
                catch (Exception ex) when (FileError(ex))
                {
                    unavailable = "Cannot save the color theme library. Check your profile permissions and restart.";
                }
            }
        }
        Refresh();

        try
        {
            preference = new ThemeProfile(directory, ThemeProfile.Preference);
            if (preference.Load() is { } data)
            {
                string choice = JsonSerializer.Deserialize<string>(data) ?? throw new InvalidDataException();
                if (choice.StartsWith("theme:", StringComparison.Ordinal))
                {
                    Selected = Find(choice[6..]);
                    if (Selected == null) preferenceWarning = "The selected color theme is unavailable. Using System Default.";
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
            else if (firstRun && LegacyMode(directory) is AppAppearance mode)
            {
                Mode = mode;
                SavePreference();
            }
        }
        catch (Exception ex) when (FileError(ex))
        {
            preference = null;
            preferenceWarning = "Cannot read the previous appearance. Using System Default.";
        }
    }

    private static AppAppearance? LegacyMode(string directory)
    {
        try
        {
            if (new ThemeProfile(directory, ThemeProfile.Legacy).Load() is not { } bytes) return null;
            using var legacy = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = legacy.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("selected", out var selected) ||
                selected.ValueKind != JsonValueKind.String) return null;
            return selected.GetString() switch
            {
                "dark" => AppAppearance.Dark,
                "light" => AppAppearance.Light,
                "system" => AppAppearance.System,
                _ => null
            };
        }
        catch (Exception ex) when (FileError(ex)) { return null; }
    }

    private void LoadDefaults(bool firstRun)
    {
        var bundled = ThemeFile.Read(DefaultPath)["themes"]!.AsArray();
        var installed = document["themes"]!.AsArray();
        var ids = installed.Select(t => t!["id"]!.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Remember even the offered IDs the user later removes. Only genuinely
        // new bundled variants are added after the one-time replacement.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (document["jamDefaultThemes"] is JsonArray previous)
            foreach (var id in previous.OfType<JsonValue>())
                if (id.TryGetValue<string>(out var value)) seen.Add(value);

        foreach (var item in bundled)
        {
            string id = item!["id"]!.ToString();
            if (seen.Add(id) && (firstRun || document["jamDefaultThemes"] is JsonArray) && !ids.Contains(id))
                installed.Add(item.DeepClone());
        }
        document["jamDefaultThemes"] = new JsonArray(seen.Order(StringComparer.OrdinalIgnoreCase)
            .Select(id => JsonValue.Create(id)).ToArray());
    }

    private static bool FileError(Exception ex) => ex is IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or CryptographicException;

    private void Refresh()
    {
        var active = Selected?.Id;
        Themes = document["themes"]!.AsArray().Select(node => new JamTheme(node!.AsObject())).ToArray();
        Selected = active == null ? null : Find(active);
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
        if (unavailable != null) return unavailable;
        if (incoming.Count == 0) return "This collection has no themes.";
        var next = document.DeepClone().AsObject();
        var items = next["themes"]!.AsArray();
        var known = Themes.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in incoming)
            if (known.Add(item!["id"]!.GetValue<string>())) items.Add(item.DeepClone());
        int added = items.Count - Themes.Count;
        int skipped = incoming.Count - added;
        if (added == 0) return $"Skipped {skipped}. All theme IDs are already in your library.";
        Save(next);
        Changed?.Invoke();
        return (added == 1 ? "Added 1 theme." : $"Added {added} themes.") +
            (skipped == 0 ? "" : $" Skipped {skipped} existing {(skipped == 1 ? "ID" : "IDs")}.");
    }

    internal string Remove(string id)
    {
        if (unavailable != null) return unavailable;
        var match = Find(id);
        if (match == null) return "Choose a theme in your library.";
        bool active = match == Selected;
        var next = document.DeepClone().AsObject();
        next["themes"]!.AsArray().RemoveAt(Themes.TakeWhile(x => x != match).Count());
        try { Save(next); }
        catch (Exception ex) when (FileError(ex)) { return $"Could not remove theme. {ex.Message}"; }
        if (active) Choose(null, AppAppearance.System, replaced: true);
        else Changed?.Invoke();
        return active ? "Theme removed. System Default selected." : "Theme removed.";
    }

    private void Save(JsonObject next)
    {
        if (!collection!.TrySave(ThemeFile.Serialize(next)))
            throw new IOException("Saved themes changed in another window. Restart before changing themes.");
        document = next;
        Refresh();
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
        if (unavailable != null) throw new IOException(unavailable);
        var copy = new JsonObject();
        foreach (var (key, value) in document)
            if (key is not ("jamDefaultThemes" or "themes")) copy[key] = value?.DeepClone();

        var themes = document["themes"]!.AsArray();
        if (id == null) copy["themes"] = themes.DeepClone();
        else
        {
            var chosen = Find(id) ?? throw new InvalidDataException("Choose a theme in your library.");
            JsonNode Clone(JamTheme theme) => themes[Themes.TakeWhile(t => t != theme).Count()]!.DeepClone();
            if (linked && Partner(chosen) is { } other)
                copy["themes"] = chosen.Dark ? new JsonArray(Clone(other), Clone(chosen))
                    : new JsonArray(Clone(chosen), Clone(other));
            else copy["themes"] = new JsonArray(Clone(chosen));
        }
        return ThemeFile.Serialize(copy);
    }
}
