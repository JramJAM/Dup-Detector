using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Media;

namespace DupDetector;

// Read only display data from JAM Theme Builder JSON. File names, descriptions,
// paths, treatments and unrecognized metadata don't belong in the local profile.
internal sealed class JamTheme
{
    internal static readonly string[] Roles = (
        "appBackground navigationBackground surface alternateSurface elevatedSurface " +
        "primaryText secondaryText navigationText disabledText decorativeBorder controlBorder " +
        "selectedBorder focusIndicator navigationFocus primaryAction onPrimaryAction " +
        "primaryHover onPrimaryHover primaryPressed onPrimaryPressed secondaryAction " +
        "onSecondaryAction inputBackground inputText placeholder inputBorder selectedBackground " +
        "selectedForeground linkText linkHover modalScrim graphicAccent successBackground " +
        "successForeground warningBackground warningForeground errorBackground errorForeground " +
        "informationBackground informationForeground").Split(' ');

    public string Id { get; }
    public string Name { get; }
    public bool Dark { get; }
    private readonly Dictionary<string, Color> colors = [];
    private readonly Dictionary<string, string> mappings = [];
    public IEnumerable<Color> Swatches => colors.Values;
    public Color this[string role] => colors[mappings[role]];

    internal JamTheme(JsonElement item)
    {
        if (item.GetProperty("schemaVersion").GetInt32() != 2) throw new InvalidDataException();
        Id = Label(item, "id");
        Name = Label(item, "name");
        Dark = item.GetProperty("appearance").GetString() switch
        {
            "dark" => true, "light" => false, _ => throw new InvalidDataException()
        };
        var swatches = item.GetProperty("swatches");
        for (int i = 1; i <= 5; i++)
        {
            string key = "s" + i;
            var hex = swatches.GetProperty(key).GetString();
            if (hex is not { Length: 7 } || hex[0] != '#' || !hex.Skip(1).All(char.IsAsciiHexDigit))
                throw new InvalidDataException();
            colors.Add(key, Color.Parse(hex));
        }
        var roles = item.GetProperty("roles");
        foreach (var role in Roles)
        {
            var source = roles.GetProperty(role).GetString();
            if (source == null || !colors.ContainsKey(source)) throw new InvalidDataException();
            mappings.Add(role, source);
        }
    }

    private static string Label(JsonElement item, string key)
    {
        string? value = item.GetProperty(key).GetString();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 160 || value.Trim() != value ||
            value.EnumerateRunes().Any(c => Rune.GetUnicodeCategory(c) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw new InvalidDataException();
        return value;
    }

    internal object DisplayData() => new
    {
        schemaVersion = 2, id = Id, name = Name, appearance = Dark ? "dark" : "light",
        swatches = colors.ToDictionary(p => p.Key, p => $"#{p.Value.R:X2}{p.Value.G:X2}{p.Value.B:X2}"),
        roles = mappings
    };
}

internal sealed class ThemeLibrary
{
    private const int MaxCount = 256;
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };
    private readonly ThemeProfile? profile;
    public IReadOnlyList<JamTheme> Themes { get; private set; } = [];
    public string Selected { get; private set; } = "system";
    public bool HasSavedSelection { get; private set; }
    public JamTheme? Current => Themes.FirstOrDefault(t => t.Id == Selected);
    public string? Warning { get; private set; }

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
        try
        {
            var store = new ThemeProfile(directory);
            if (store.Load() is { } data)
            {
                using var document = JsonDocument.Parse(data, Strict);
                var root = document.RootElement;
                _ = root.GetProperty("revision").GetGuid();
                _ = root.GetProperty("themes").GetArrayLength();
                var entries = Parse(root);
                var selected = root.GetProperty("selected").GetString();
                if (selected is not ("light" or "dark" or "system") && !entries.Any(t => t.Id == selected))
                    throw new InvalidDataException();
                Selected = selected!;
                Themes = entries.AsReadOnly();
                HasSavedSelection = true;
            }
            // An invalid profile must never be overwritten with fallback settings.
            profile = store;
        }
        catch (Exception)
        {
            Warning = "Could not read saved themes. The previous file is safe. Check your profile and restart.";
        }
    }

    private static List<JamTheme> Parse(JsonElement root)
    {
        if (root.GetProperty("schemaVersion").GetInt32() != 2) throw new InvalidDataException();
        if (!root.TryGetProperty("themes", out var items))
            items = JsonSerializer.SerializeToElement(new[] { root });
        if (items.GetArrayLength() > MaxCount) throw new InvalidDataException();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "system", "dark", "light" };
        var themes = new List<JamTheme>();
        foreach (var item in items.EnumerateArray())
        {
            var theme = new JamTheme(item);
            if (!ids.Add(theme.Id)) throw new InvalidDataException();
            themes.Add(theme);
        }
        return themes;
    }

    public string Import(string file)
    {
        List<JamTheme> incoming;
        try
        {
            if (!string.Equals(Path.GetExtension(file), ".json", StringComparison.OrdinalIgnoreCase))
                return "Choose a local JSON file.";
            var data = ThemeProfile.ReadImport(file);
            if (data == null) return "Choose a JSON file no larger than 2 MiB.";
            int offset = data.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
            using var document = JsonDocument.Parse(data.AsMemory(offset), Strict);
            incoming = Parse(document.RootElement);
        }
        catch (Exception)
        {
            return "Choose a readable JAM version 2 theme or collection. Check the IDs, colors and roles.";
        }
        if (incoming.Count == 0) return "This collection is empty.";
        var ids = Themes.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = incoming.Where(t => !ids.Contains(t.Id)).ToArray();
        if (added.Length == 0) return "All these themes are already in your library.";
        if (Themes.Count + added.Length > MaxCount) return "You can keep up to 256 themes.";
        if (!Save([.. Themes, .. added], Selected)) return Warning!;
        int skipped = incoming.Count - added.Length;
        return $"Added {added.Length} theme{(added.Length == 1 ? "" : "s")}." +
            (skipped == 0 ? "" : $" Skipped {skipped} already in your library.");
    }

    public bool Remove(string id) => Themes.Any(t => t.Id == id) &&
        Save(Themes.Where(t => t.Id != id).ToList(), id == Selected ? "system" : Selected);

    public bool Select(string id) => (id is "system" or "light" or "dark" || Themes.Any(t => t.Id == id)) &&
        Save(Themes, id);

    private bool Save(IReadOnlyList<JamTheme> entries, string selected)
    {
        if (profile == null) return false;
        try
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 2, revision = Guid.NewGuid(), selected, themes = entries.Select(t => t.DisplayData())
            });
            if (data.Length > ThemeProfile.MaxBytes)
            {
                Warning = "The theme library would exceed 2 MiB. Choose a smaller collection.";
                return false;
            }
            if (!profile.TrySave(data))
            {
                Warning = "Saved themes changed in another window. Restart before changing themes.";
                return false;
            }
            Themes = Array.AsReadOnly(entries.ToArray());
            Selected = selected;
            HasSavedSelection = true;
            Warning = null;
            return true;
        }
        catch (Exception)
        {
            Warning = "Could not save the theme change. Check your profile permissions and try again.";
            return false;
        }
    }
}
