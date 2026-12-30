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
        Replacement(scratch);
        Ownership(scratch);
        Unpaired(scratch);
        var profile = Path.Combine(scratch, "Profile");
        string jam = WriteCatalog(scratch);
        var library = new ThemeLibrary(profile, jam);
        var saved = Path.Combine(profile, "User Themes.json");
        Check(library.Warning == null && !library.HasSavedSelection && library.Mode == AppAppearance.System &&
            library.Selected == null && !File.Exists(saved), "fresh library does not seed personal file");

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
        RejectInvalid(scratch, library, single, source, saved);
        var stale = new ThemeLibrary(profile, jam);
        Check(library.Import(source) == "Added 1 theme." && library.Warning == null &&
            library.CreatePreviews(false).Single(p => p.Current.Id == "night").Alternate == null,
            "single theme with missing partner");
        File.WriteAllText(Path.Combine(scratch, "stale.json"), Theme("late", "Late").ToJsonString());
        Check(!stale.Import(Path.Combine(scratch, "stale.json")).StartsWith("Added") &&
            Collection(File.ReadAllBytes(saved), 1)["themes"]![0]!["id"]!.ToString() == "night",
            "stale window cannot replace saved library");

        var personal = Collection(File.ReadAllBytes(saved), 1);
        personal["custom"] = 12;
        File.WriteAllText(saved, personal.ToJsonString());
        WriteCatalog(scratch, day);
        library.Reload();
        var cards = library.CreatePreviews(false);
        Check(cards.Single().Current.Id == "day" && cards.Single().Alternate?.Id == "night", "cross-file pairing");
        cards[0].Toggle();
        Check(!cards[0].FollowMode(false) && library.CreatePreviews(false, cards)[0].Current.Dark &&
            !library.CreatePreviews(false)[0].Current.Dark && !library.HasSavedSelection, "preview stays local");
        Check(library.CreatePreviews(true).Single().Current.Dark, "dark preview");
        var collection = Path.Combine(scratch, "two-source.json");
        var incoming = new JsonObject { ["Source"] = "other", ["external"] = 8,
            ["themes"] = new JsonArray(Theme("NIGHT", "Conflict"), Theme("extra", "Extra")) };
        File.WriteAllText(collection, incoming.ToJsonString());
        Check(library.Import(collection) == "Added 1 theme. Skipped 1 existing ID." &&
            library.Import(collection).StartsWith("Skipped 2.") && library.Themes.Count == 3, "append only new IDs");
        library.Select("NIGHT");
        var loaded = new ThemeLibrary(profile, jam);
        Check(loaded.HasSavedSelection && loaded.Selected is { Id: "night", Dark: true, Name: "Night",
            Description: "Round trip", ScrimOpacity: 0 } current && current.Swatches.Count() == 5 &&
            current["primaryText"].R == 0xfe && current["appBackground"].G == 0x23 &&
            loaded.SelectionLabel == "Night (Dark)", "role mappings, opacity and choice survive restart");
        Check(library.Partner(library.Selected!)?.Id == "day", "case insensitive two-way pair");
        stale.Switch(AppAppearance.Light);
        Check(stale.Warning != null && new ThemeLibrary(profile, jam).Selected?.Id == "night", "stale preference preserved");
        var raw = File.ReadAllBytes(saved);
        var stored = Collection(raw, 2);
        Check(!stored.ContainsKey("external") && stored["custom"]!.ToString() == "12" &&
            !stored.ContainsKey("jamDefaultThemes"), "preserve only local file metadata");
        var combined = Collection(loaded.Export("night", linked: true), 2);
        Check(combined["custom"]!.ToString() == "12" && combined["catalog"]!.ToString() == "sample",
            "cross-source pair retains both collections' metadata");
        var pair = combined["themes"]!.AsArray();
        Check(pair[0]!["id"]!.ToString() == "day" && pair[0]!["scrimOpacity"] == null &&
            pair[1]!["id"]!.ToString() == "night" && pair[1]!["extension"]!["Source"]!.ToString() == "nested" &&
            pair[1]!["treatments"]!["extra"]!.ToString() == "3" && pair[1]!["treatments"]!["hover"] == null &&
            pair[1]!["sourceOrder"] == null && pair[1]!["schemaVersion"] == null && pair[1]!["scrimOpacity"]!.ToString() == "0",
            "linked export light first, preserves extensions and normalizes legacy fields");
        var exported = Path.Combine(scratch, "single.json");
        var missing = Path.Combine(scratch, "Absent", "JAM Themes.json");
        var other = new ThemeLibrary(Path.Combine(scratch, "Other"), missing);
        File.WriteAllBytes(exported, loaded.Export("day", linked: true));
        var roundTrip = new ThemeLibrary(Path.Combine(scratch, "RoundTrip"), missing);
        Check(roundTrip.Import(exported) == "Added 2 themes." &&
            roundTrip.CreatePreviews(true).Single().Alternate?.Id == "day", "linked export round trip");
        foreach (var id in new[] { "night", "day" })
        {
            var bytes = library.Export(id);
            var variant = Collection(bytes, 1);
            Check(variant["themes"]![0]!["pairedThemeId"] != null &&
                variant.ContainsKey("custom") == (id == "night") && variant.ContainsKey("catalog") == (id == "day"),
                "single keeps external link and only its owner's metadata");
            File.WriteAllBytes(exported, bytes);
            Check(other.Import(exported) == "Added 1 theme.", "reimport exported variant");
        }
        Check(other.CreatePreviews(false).Single(p => p.Current.Id == "day").Alternate?.Id == "night",
            "separate exports relink");
        loaded.ToggleAppearance(true, false);
        Check(loaded.Selected?.Id == "day" && new ThemeLibrary(profile, jam).Selected?.Id == "day" &&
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
        Check(loaded.Selected == null && new ThemeLibrary(profile, jam).Mode == AppAppearance.System, "remove active theme");
        foreach (var mode in Enum.GetValues<AppAppearance>())
        {
            loaded.Switch(mode);
            Check(new ThemeLibrary(profile, jam).Mode == mode, "built-in selection persists");
        }
        Check(File.ReadAllBytes(source).SequenceEqual(before) && Directory.GetFiles(profile).Length == 2,
            "source untouched and no staging files");
        byte[] corrupt = "bad data"u8.ToArray();
        File.WriteAllBytes(saved, corrupt);
        var broken = new ThemeLibrary(profile, jam);
        Check(broken.Warning != null && !broken.Import(source).StartsWith("Added") && File.ReadAllBytes(saved).SequenceEqual(corrupt),
            "preserve unreadable profile");
        Console.WriteLine("PASS independent theme files, ownership, validation, pairing, private preference and exports");
    }

    private static string WriteCatalog(string folder, params JsonObject[] themes)
    {
        string jam = Path.Combine(folder, "JAM Themes.json");
        var catalog = new JsonObject { ["Source"] = "other", ["catalog"] = "sample", ["themes"] = new JsonArray(themes) };
        File.WriteAllText(jam, catalog.ToJsonString());
        return jam;
    }

    private static void Replacement(string scratch)
    {
        var folder = Directory.CreateDirectory(Path.Combine(scratch, "Replacement")).FullName;
        var profile = Directory.CreateDirectory(Path.Combine(folder, "Settings")).FullName;
        string saved = Path.Combine(profile, "User Themes.json");
        var legacy = new[] { "appearance.dat", "color-themes-v1.json" }.Select(f => Path.Combine(profile, f)).ToArray();
        string obsolete = new JsonObject { ["selected"] = "dark", ["themes"] = new JsonArray(Theme("old", "Old")) }.ToJsonString();
        foreach (var file in legacy) File.WriteAllText(file, obsolete);
        string jam = WriteCatalog(folder, Enumerable.Range(0, 10).Select(i => Theme($"d{i}", $"Default {i}")).ToArray());
        byte[] original = File.ReadAllBytes(jam);
        var library = new ThemeLibrary(profile, jam);
        Check(library.Themes.Count == 10 && library.Mode == AppAppearance.System && !library.HasSavedSelection &&
            library.Import(jam).StartsWith("Skipped 10.") && !File.Exists(saved), "ignore obsolete files and unchanged defaults");
        string source = Path.Combine(folder, "add.json");
        File.WriteAllText(source, new JsonObject { ["themes"] = new JsonArray(Theme("p1", "Zed"),
            Theme("p2", "Alpha"), Theme("p3", "Default 2")) }.ToJsonString());
        Check(library.Import(source) == "Added 3 themes." && library.Themes.Count == 13 &&
            original.SequenceEqual(File.ReadAllBytes(jam)), "10 + 3 with equal names, import writes personal file only");
        var names = library.CreatePreviews(false).Select(card => card.Current.Name).ToArray();
        Check(names.SequenceEqual(names.Order(StringComparer.CurrentCultureIgnoreCase)), "one alphabetized list");
        byte[] personal = File.ReadAllBytes(saved);
        Collection(personal, 3);
        library.Select("p1");
        library.Remove("D0");
        library.Remove("d1");
        Check(Collection(File.ReadAllBytes(jam), 8)["catalog"]!.ToString() == "sample" &&
            library.Themes.Count == 11 && new ThemeLibrary(profile, jam).Themes.All(t => t.Id is not ("d0" or "d1")),
            "deleting two defaults persists only in JAM");
        WriteCatalog(folder, Enumerable.Range(0, 4).Select(i => Theme($"new{i}", $"New {i}")).ToArray());
        library.Reload();
        Check(library.Themes.Count == 7 && library.Selected?.Id == "p1" &&
            library.Themes.All(t => !t.Id.StartsWith('d')), "replacement yields 4 + 3");
        File.WriteAllBytes(jam, original);
        library.Reload();
        Check(library.Themes.Count == 13 && library.Themes.Any(t => t.Id == "d0"), "restored defaults return");
        WriteCatalog(folder);
        library.Reload();
        Check(library.Themes.Count == 3 && library.Selected?.Id == "p1" &&
            ThemeFile.Read(jam)["themes"]!.AsArray().Count == 0, "empty defaults stay empty");
        File.WriteAllText(jam, "broken");
        library.Reload();
        Check(library.Warning != null && library.Themes.Count == 3 && library.Selected?.Id == "p1" &&
            File.ReadAllText(jam) == "broken", "corrupt defaults leave personal selection available");
        File.Delete(jam);
        library = new ThemeLibrary(profile, jam);
        Check(library.Themes.Count == 3 && library.Selected?.Id == "p1" && !File.Exists(jam) &&
            File.ReadAllBytes(saved).SequenceEqual(personal) && legacy.All(file => File.ReadAllText(file) == obsolete),
            "missing defaults and unchanged personal and obsolete files");
        File.WriteAllBytes(jam, original);
        File.WriteAllText(saved, "broken");
        library.Reload();
        Check(library.Warning != null && library.Themes.Count == 10 && library.Selected == null &&
            library.Mode == AppAppearance.System && !library.Import(source).StartsWith("Added") &&
            File.ReadAllText(saved) == "broken", "invalid personal file preserves defaults and prevents overwrite");
        library.Select("d2");
        var changed = Theme("d2", "Renamed");
        changed["swatches"]!["s1"] = "#456789";
        WriteCatalog(folder, changed);
        library.Reload();
        Check(library.Selected is { Name: "Renamed" } selected && selected.Swatch("s1") == "#456789",
            "reload updates the selected default's name and colors");
        File.Delete(jam);
        library.Reload();
        Check(library.Selected == null && library.Mode == AppAppearance.System, "missing selected default");
    }

    private static void Ownership(string scratch)
    {
        string folder = Directory.CreateDirectory(Path.Combine(scratch, "Ownership")).FullName;
        string profile = Path.Combine(folder, "Settings");
        string saved = Path.Combine(profile, "User Themes.json");
        string jam = WriteCatalog(folder, Theme("id", "Default"));
        string source = Path.Combine(folder, "own.json");
        File.WriteAllText(source, Theme("ID", "Personal").ToJsonString());
        var library = new ThemeLibrary(profile, jam);
        var stale = new ThemeLibrary(profile, jam);
        var original = File.ReadAllBytes(jam);
        Check(library.Import(source) == "Added 1 theme." && library.Themes.Single().Name == "Personal" &&
            library.OwnerName("id") == "User Themes.json", "personal wins case-insensitive collision");
        Check(Collection(library.Export(), 1)["themes"]![0]!["name"]!.ToString() == "Personal",
            "full export includes only visible variant");
        stale.Remove("id");
        Check(File.ReadAllBytes(jam).SequenceEqual(original), "stale owner cannot delete shadowed default");
        library.Remove("id");
        Check(library.Themes.Single().Name == "Default" && library.OwnerName("ID") == "JAM Themes.json" &&
            File.ReadAllBytes(jam).SequenceEqual(original), "removing override reveals default");
        Collection(File.ReadAllBytes(saved), 0);
        WriteCatalog(folder, Theme("id", "Updated"));
        library.Remove("id");
        Check(new ThemeLibrary(profile, jam).Themes.Single().Name == "Updated", "stale default deletion rejected");
        library.Reload();
        File.SetAttributes(jam, File.GetAttributes(jam) | FileAttributes.ReadOnly);
        try
        {
            library.Remove("id");
            Check(library.Themes.Count == 1 && new ThemeLibrary(profile, jam).Themes.Count == 1,
                "read-only default cannot be deleted");
            Check(library.Import(source) == "Added 1 theme.", "read-only JAM does not block personal changes");
        }
        finally { File.SetAttributes(jam, File.GetAttributes(jam) & ~FileAttributes.ReadOnly); }
        library.Remove("id");
        library.Remove("id");
        Collection(File.ReadAllBytes(jam), 0);
        Collection(File.ReadAllBytes(saved), 0);
        Check(new ThemeLibrary(profile, jam).Themes.Count == 0, "clearing both leaves valid empty collections");
    }

    private static void Unpaired(string scratch)
    {
        var profile = Path.Combine(scratch, "Links");
        var jam = Path.Combine(scratch, "Missing", "JAM Themes.json");
        var library = new ThemeLibrary(profile, jam);
        Check(library.Themes.Count == 0 && library.CurrentName == "System Default", "missing both files");
        library.Switch(AppAppearance.Light);
        Check(new ThemeLibrary(profile, jam).Mode == AppAppearance.Light, "manual mode without collections");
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
        var loaded = new ThemeLibrary(profile, jam);
        Check(loaded.Selected?.Id == "System" && loaded.SelectionLabel == "Unpaired" &&
            Collection(loaded.Export("System"), 1)["themes"]![0]!["pairedThemeId"]!.ToString() == "first",
            "opaque theme IDs are distinct from standard modes");
        loaded.ToggleAppearance(false, false);
        Check(loaded.Mode == AppAppearance.Dark && loaded.Selected == null, "one-way link ignores its target");

        loaded.Select("first");
        var local = Collection(File.ReadAllBytes(Path.Combine(profile, "User Themes.json")), 3);
        local["themes"] = new JsonArray();
        File.WriteAllText(Path.Combine(profile, "User Themes.json"), local.ToJsonString());
        var cleared = new ThemeLibrary(profile, jam);
        Check(cleared.Themes.Count == 0 && cleared.Selected == null && cleared.Mode == AppAppearance.System &&
            cleared.Warning != null, "respect empty library and fall back when selected ID is missing");
        Check(!File.Exists(jam), "imports never create missing defaults");
        Check(cleared.Import(source).StartsWith("Added") && new ThemeLibrary(profile, jam).Selected == null,
            "a missing selection does not reactivate after import");
    }

    private static void RejectInvalid(string scratch, ThemeLibrary library, string single, string source, string saved)
    {
        void Reject(string contents, string name = "bad.json")
        {
            string file = Path.Combine(scratch, name);
            File.WriteAllText(file, contents);
            library.Import(file);
            Check(library.Themes.Count == 0 && !File.Exists(saved),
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
            Check(library.Themes.Count == 0, "ignore links and special files");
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
