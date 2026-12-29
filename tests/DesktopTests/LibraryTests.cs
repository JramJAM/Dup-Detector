using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DupDetector;

internal static class LibraryTests
{
    private static JsonObject Theme(string id, string name, bool dark = true) =>
        JsonSerializer.SerializeToNode(new
        {
            schemaVersion = 2, id, name, appearance = dark ? "dark" : "light",
            swatches = new { s1 = "#012345", s2 = "#345678", s3 = "#6789ab", s4 = "#abcdef", s5 = "#fedcba" },
            roles = JamTheme.Roles.ToDictionary(role => role, role => role == "primaryText" ? "s5" : "s1")
        })!.AsObject();

    private static JsonObject Collection(byte[] bytes, int count)
    {
        var json = JsonNode.Parse(bytes, documentOptions: new() { AllowDuplicateProperties = false })!.AsObject();
        Check(json["Source"]?.ToString() == "https://github.com/JramJAM" &&
            json["themes"]!.AsArray().Count == count && !json.ContainsKey("selected"), "collection header and count");
        ThemeFile.Validate(json);
        return json;
    }

    internal static void Run(string scratch)
    {
        var bundled = File.ReadAllBytes(ThemeLibrary.DefaultPath);
        var canonical = Collection(bundled, 26);
        var profile = Path.Combine(scratch, "Profile");
        var library = new ThemeLibrary(profile);
        var saved = Path.Combine(profile, ThemeProfile.Collection);
        Check(library.Warning == null && !library.HasSavedSelection && library.Mode == AppAppearance.System &&
            library.Selected == null && JsonNode.DeepEquals(Collection(library.Export(), 26), canonical),
            "fresh library matches bundled themes");
        var cards = library.CreatePreviews(false);
        Check(cards.Count == 13 && cards.All(c => c.Current is { Dark: false } && c.Alternate is { Dark: true }) &&
            cards.Select(c => c.Current.Name).SequenceEqual(cards.Select(c => c.Current.Name)
                .Order(StringComparer.CurrentCultureIgnoreCase)), "thirteen sorted pairs");
        cards[0].Toggle();
        Check(!cards[0].FollowMode(false) && library.CreatePreviews(false, cards)[0].Current.Dark &&
            !library.CreatePreviews(false)[0].Current.Dark && !library.HasSavedSelection, "preview stays local");
        Check(library.CreatePreviews(true).All(p => p.Current.Dark), "dark previews");

        var source = Path.Combine(scratch, "one-source.JSON");
        var night = Theme("night", "Night");
        night["pairedThemeId"] = "DAY";
        night["sourceOrder"] = 2;
        night["description"] = "Round trip";
        night["treatments"] = new JsonObject { ["hover"] = "old", ["scrimOpacity"] = 0, ["extra"] = 3 };
        night["extension"] = new JsonObject { ["Source"] = "nested", ["schemaVersion"] = 7 };
        var day = Theme("day", "Day", false);
        day["pairedThemeId"] = "Night";
        day["scrimOpacity"] = 0.48;
        var single = night.ToJsonString();
        File.WriteAllText(source, single, new UTF8Encoding(true));
        var before = File.ReadAllBytes(source);
        RejectInvalid(scratch, library, single, source);
        var stale = new ThemeLibrary(profile);
        Check(library.Import(source) == "Added 1 theme." && library.Warning == null &&
            library.CreatePreviews(false).Single(p => p.Current.Id == "night").Alternate == null,
            "single theme with missing partner");
        Check(stale.Import(source).Contains("changed in another window") && stale.Themes.Count == 26,
            "stale window cannot replace saved library");

        var collection = Path.Combine(scratch, "two-source.json");
        var incoming = new JsonObject { ["Source"] = "other", ["external"] = 8,
            ["themes"] = new JsonArray(Theme("NIGHT", "Conflict"), day) };
        File.WriteAllText(collection, incoming.ToJsonString());
        Check(library.Import(collection) == "Added 1 theme. Skipped 1 existing ID." &&
            library.Import(collection).StartsWith("Skipped 2.") && library.Themes.Count == 28, "append only new IDs");
        library.Select("NIGHT");
        var loaded = new ThemeLibrary(profile);
        Check(loaded.HasSavedSelection && loaded.Selected is { Id: "night", Dark: true, Name: "Night",
            Description: "Round trip", ScrimOpacity: 0 } current && current.Swatches.Count() == 5 &&
            current["primaryText"].R == 0xfe && current["appBackground"].G == 0x23 &&
            loaded.SelectionLabel == "Night (Dark)", "role mappings, opacity and choice survive restart");
        Check(library.Partner(library.Selected!)?.Id == "day", "case insensitive two-way pair");
        stale.Switch(AppAppearance.Light);
        Check(stale.Warning != null && new ThemeLibrary(profile).Selected?.Id == "night", "stale preference preserved");
        var raw = File.ReadAllBytes(saved);
        var stored = Collection(raw, 28);
        Check(!stored.ContainsKey("external") && stored["jamDefaultThemes"]!.AsArray().Count == 26,
            "library maintains local metadata only");
        var pair = Collection(loaded.Export("night", linked: true), 2)["themes"]!.AsArray();
        Check(pair[0]!["id"]!.ToString() == "day" && pair[0]!["scrimOpacity"] == null &&
            pair[1]!["id"]!.ToString() == "night" && pair[1]!["extension"]!["Source"]!.ToString() == "nested" &&
            pair[1]!["treatments"]!["extra"]!.ToString() == "3" && pair[1]!["treatments"]!["hover"] == null &&
            pair[1]!["sourceOrder"] == null && pair[1]!["schemaVersion"] == null && pair[1]!["scrimOpacity"]!.ToString() == "0",
            "linked export light first, preserves extensions and normalizes legacy fields");
        var exported = Path.Combine(scratch, "single.json");
        var other = new ThemeLibrary(Path.Combine(scratch, "Other"));
        foreach (var id in new[] { "night", "day" })
        {
            var bytes = library.Export(id);
            Check(Collection(bytes, 1)["themes"]![0]!["pairedThemeId"] != null, "single keeps external link");
            File.WriteAllBytes(exported, bytes);
            Check(other.Import(exported) == "Added 1 theme.", "reimport exported variant");
        }
        Check(other.CreatePreviews(false).Single(p => p.Current.Id == "day").Alternate?.Id == "night",
            "separate exports relink");
        loaded.ToggleAppearance(true, false);
        Check(loaded.Selected?.Id == "day" && new ThemeLibrary(profile).Selected?.Id == "day" &&
            File.ReadAllBytes(saved).SequenceEqual(raw), "switching variants only writes the preference");
        var preference = Path.Combine(profile, ThemeProfile.Preference);
        if (OperatingSystem.IsWindows())
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(preference)).Contains("theme:day"), "Windows protected preference");
        else
            foreach (var path in new[] { profile, saved, preference })
                Check(((int)File.GetUnixFileMode(path) & 0x3f) == 0, "private Linux permissions");
        loaded.ToggleAppearance(false, true);
        Check(loaded.Selected == null && loaded.Mode == AppAppearance.System, "reset overrides pairing");
        loaded.Select("night");
        loaded.Remove("day");
        loaded.ToggleAppearance(true, false);
        Check(loaded.Selected == null && loaded.Mode == AppAppearance.Light, "unpaired falls back to manual mode");
        loaded.Select("night");
        loaded.Remove("night");
        Check(loaded.Selected == null && new ThemeLibrary(profile).Mode == AppAppearance.System, "remove active theme");
        foreach (var mode in Enum.GetValues<AppAppearance>())
        {
            loaded.Switch(mode);
            Check(new ThemeLibrary(profile).Mode == mode, "built-in selection persists");
        }
        Check(File.ReadAllBytes(source).SequenceEqual(before) && Directory.GetFiles(profile).Length == 2,
            "source untouched and no staging files");
        byte[] corrupt = "bad data"u8.ToArray();
        File.WriteAllBytes(saved, corrupt);
        var broken = new ThemeLibrary(profile);
        Check(broken.Warning != null && broken.Import(source) == broken.Warning && File.ReadAllBytes(saved).SequenceEqual(corrupt),
            "preserve unreadable profile");
        Upgrade(scratch, canonical, source);
        Unpaired(scratch);
        Check(File.ReadAllBytes(ThemeLibrary.DefaultPath).SequenceEqual(bundled), "protected bundled file");
        Console.WriteLine("PASS canonical upgrade, versioned profile, validation, pairing, private preference and exports");
    }

    private static void Upgrade(string scratch, JsonObject canonical, string source)
    {
        var profile = Path.Combine(scratch, "Upgrade");
        var oldId = canonical["themes"]![0]!["id"]!.ToString();
        var legacy = new ThemeProfile(profile, ThemeProfile.Legacy);
        Check(legacy.TrySave(JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 2, revision = Guid.NewGuid(), selected = oldId,
            themes = new[] { Theme(oldId, "Legacy override"), Theme("extra", "Legacy custom") }
        })), "create pre-upgrade profile");
        var previous = File.ReadAllBytes(legacy.FilePath);
        var library = new ThemeLibrary(profile);
        Check(library.Selected == null && library.Mode == AppAppearance.System &&
            JsonNode.DeepEquals(Collection(library.Export(), 26), canonical), "replace all legacy copies and choices once");
        var local = Collection(File.ReadAllBytes(library.CollectionPath!), 26);
        local["extension"] = new JsonObject { ["Source"] = "local" };
        File.WriteAllText(library.CollectionPath!, local.ToJsonString());
        library = new ThemeLibrary(profile);
        library.Remove(oldId);
        library.Import(source);
        library.Select("night");
        var second = new ThemeLibrary(profile);
        Check(second.Themes.Count == 26 && second.Themes.All(t => t.Id != oldId) && second.Selected?.Id == "night" &&
            Collection(second.Export("night"), 1)["extension"]!["Source"]!.ToString() == "local" &&
            previous.SequenceEqual(File.ReadAllBytes(legacy.FilePath)), "preserve additions, removals, selection and old file");
        var manual = Path.Combine(scratch, "Manual");
        Check(new ThemeProfile(manual, ThemeProfile.Legacy).TrySave(JsonSerializer.SerializeToUtf8Bytes(new
            { schemaVersion = 2, revision = Guid.NewGuid(), selected = "dark", themes = Array.Empty<object>() })) &&
            new ThemeLibrary(manual).Mode == AppAppearance.Dark, "retain legacy standard mode");
        new ThemeLibrary(manual).Switch(AppAppearance.Light);
        Check(new ThemeLibrary(manual).Mode == AppAppearance.Light, "do not repeat migration");
    }

    private static void Unpaired(string scratch)
    {
        var profile = Path.Combine(scratch, "Links");
        var library = new ThemeLibrary(profile);
        var oneWay = Theme("System", "Unpaired", false);
        var first = Theme("first", "Same mode");
        var second = Theme("second", "Same mode");
        oneWay["pairedThemeId"] = "first";
        first["pairedThemeId"] = "second";
        second["pairedThemeId"] = "first";
        var source = Path.Combine(scratch, "links.json");
        File.WriteAllText(source, new JsonObject { ["themes"] = new JsonArray(oneWay, first, second) }.ToJsonString());
        Check(library.Import(source) == "Added 3 themes." &&
            library.CreatePreviews(true).Count(card => card.Alternate == null) == 3,
            "one-way and same-mode links cannot hide variants");
        library.Select("system");
        var loaded = new ThemeLibrary(profile);
        Check(loaded.Selected?.Id == "System" && loaded.SelectionLabel == "Unpaired" &&
            Collection(loaded.Export("System", linked: true), 1)["themes"]![0]!["pairedThemeId"]!.ToString() == "first",
            "opaque theme IDs are distinct from standard modes");
        loaded.ToggleAppearance(false, false);
        Check(loaded.Mode == AppAppearance.Dark && loaded.Selected == null, "one-way link ignores its target");

        loaded.Select("first");
        var local = Collection(File.ReadAllBytes(library.CollectionPath!), 29);
        local["themes"] = new JsonArray();
        File.WriteAllText(library.CollectionPath!, local.ToJsonString());
        var cleared = new ThemeLibrary(profile);
        Check(cleared.Themes.Count == 0 && cleared.Selected == null && cleared.Mode == AppAppearance.System &&
            cleared.Warning != null, "respect empty library and fall back when selected ID is missing");
        Check(cleared.Import(ThemeLibrary.DefaultPath) == "Added 26 themes." &&
            new ThemeLibrary(profile).CreatePreviews(false).Count == 13, "explicitly restore defaults");
    }

    private static void RejectInvalid(string scratch, ThemeLibrary library, string single, string source)
    {
        var initial = File.ReadAllBytes(library.CollectionPath!);
        void Reject(string contents, string name = "bad.json")
        {
            string file = Path.Combine(scratch, name);
            File.WriteAllText(file, contents);
            library.Import(file);
            Check(library.Themes.Count == 26 && File.ReadAllBytes(library.CollectionPath!).SequenceEqual(initial),
                "invalid import changed library");
        }
        Reject("{");
        Reject(single, "wrong.txt");
        Reject(single.Replace("\"schemaVersion\":2", "\"schemaVersion\":1"));
        Reject(single.Replace("#012345", "#01234X"));
        Reject(single.Replace("\"primaryText\":\"s5\"", "\"primaryText\":\"s6\""));
        Reject(single.Replace("\"appBackground\"", "\"unknown\""));
        Reject(single.Replace("\"id\":", "\"id\":\"conflict\",\"id\":"));
        Reject(single.Replace("\"scrimOpacity\":0", "\"scrimOpacity\":1.000000000000000000001"));
        Reject(JsonSerializer.Serialize(new { themes = new[] { Theme("night", "One"), Theme("NIGHT", "Copy") } }));
        Reject(JsonSerializer.Serialize(new { themes = new[] { Theme("night", "One"), Theme("other", "") } }));
        Reject(single + new string(' ', ThemeFile.MaxBytes));
        if (OperatingSystem.IsLinux())
        {
            var link = Path.Combine(scratch, "link.json");
            File.CreateSymbolicLink(link, source);
            library.Import(link);
            var pipe = Path.Combine(scratch, "pipe.json");
            Check(mkfifo(pipe, 0x180) == 0, "create synthetic pipe");
            library.Import(pipe);
            Check(library.Themes.Count == 26, "ignore links and special files");
        }
    }

    private static void Check(bool ok, string detail)
    {
        if (ok) return;
        Console.Error.WriteLine($"FAIL theme library ({detail})");
        throw new InvalidOperationException(detail);
    }

    [DllImport("libc")]
    private static extern int mkfifo(string path, uint mode);
}
