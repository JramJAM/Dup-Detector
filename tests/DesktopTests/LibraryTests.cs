using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DupDetector;

internal static class LibraryTests
{
    private const string PrivateMarker = "sample-source-metadata";
    private static object Theme(string id, string name, bool dark = true) => new
    {
        schemaVersion = 2, id, name, appearance = dark ? "dark" : "light",
        swatches = new { s1 = "#012345", s2 = "#345678", s3 = "#6789ab", s4 = "#abcdef", s5 = "#fedcba" },
        roles = JamTheme.Roles.ToDictionary(role => role, role => role == "primaryText" ? "s5" : "s1"),
        description = PrivateMarker, sourcePath = PrivateMarker, treatments = new[] { PrivateMarker }
    };

    internal static void Run(string scratch)
    {
        var profile = Path.Combine(scratch, "Profile");
        var saved = Path.Combine(profile, "appearance.dat");
        var source = Path.Combine(scratch, "one-source.JSON");
        var night = Theme("night", "Night");
        var day = Theme("day", "Day", dark: false);
        var single = JsonSerializer.Serialize(night);
        File.WriteAllText(source, single, new UTF8Encoding(true));
        var library = new ThemeLibrary(profile);
        var beforeImport = new ThemeLibrary(profile);
        Check(!Directory.Exists(profile) && library.Warning == null && !library.HasSavedSelection &&
            library.Selected == "system" && library.Current == null, "opening is read-only");

        void Reject(string contents, string name = "bad.json")
        {
            string file = Path.Combine(scratch, name);
            File.WriteAllText(file, contents);
            library.Import(file);
            Check(!Directory.Exists(profile) && library.Themes.Count == 0, "invalid import created a profile");
        }

        Reject("{");
        Reject(single, "wrong.txt");
        Reject(single.Replace("\"schemaVersion\":2", "\"schemaVersion\":1"));
        Reject(single.Replace("#012345", "#01234X"));
        Reject(single.Replace("\"primaryText\":\"s5\"", "\"primaryText\":\"s6\""));
        Reject(single.Replace("\"appBackground\"", "\"unknown\""));
        Reject(single.Replace("\"id\":", "\"id\":\"conflict\",\"id\":"));
        Reject(JsonSerializer.Serialize(Theme("System", "Reserved")));
        Reject(JsonSerializer.Serialize(Theme("night", "Misleading\u202etext")));
        Reject(JsonSerializer.Serialize(new { schemaVersion = 2, themes = new[] { night, Theme("NIGHT", "Copy") } }));
        Reject(JsonSerializer.Serialize(new { schemaVersion = 2, themes = new[] { night, Theme("other", "") } }));
        Reject(JsonSerializer.Serialize(new { schemaVersion = 2, themes = Enumerable.Range(0, 257)
            .Select(i => Theme($"theme-{i}", "Excess")) }));
        Reject(single + new string(' ', 2 * 1024 * 1024));

        if (OperatingSystem.IsLinux())
        {
            var link = Path.Combine(scratch, "link.json");
            File.CreateSymbolicLink(link, source);
            library.Import(link);
            var pipe = Path.Combine(scratch, "pipe.json");
            Check(mkfifo(pipe, 0x180) == 0, "create synthetic pipe");
            library.Import(pipe);
            Check(library.Themes.Count == 0 && !Directory.Exists(profile), "ignore links and special files");
        }

        library.Import(source);
        Check(library.Themes.Count == 1 && library.HasSavedSelection && library.Warning == null, "single theme import");
        Check(!beforeImport.Select("dark") && beforeImport.Warning != null, "stale empty profile");
        var collection = Path.Combine(scratch, "two-source.json");
        File.WriteAllText(collection, JsonSerializer.Serialize(new { schemaVersion = 2, themes = new[] { night, day } }));
        library.Import(collection);
        library.Import(collection);
        Check(library.Themes.Count == 2 && library.Themes[1].Name == "Day" && !library.Themes[1].Dark,
            "append only new IDs");
        Check(!library.Select("missing") && !library.Remove("missing") && library.Select("night"), "select valid ID");

        var loaded = new ThemeLibrary(profile);
        Check(loaded.HasSavedSelection && loaded.Selected == "night" &&
            loaded.Current is { Dark: true, Name: "Night" } current && current.Swatches.Count() == 5 &&
            current["primaryText"].R == 0xfe && current["appBackground"].G == 0x23, "selection and colors round trip");
        var raw = File.ReadAllBytes(saved);
        var display = new ThemeProfile(profile).Load()!;
        string json = Encoding.UTF8.GetString(display);
        Check(!json.Contains(PrivateMarker) && !json.Contains("one-source") && !json.Contains("two-source") &&
            !json.Contains("sourcePath") && !json.Contains("treatments") && !json.Contains("description"),
            "display fields only");
        if (OperatingSystem.IsWindows())
            Check(!raw.SequenceEqual(display) && !Encoding.UTF8.GetString(raw).Contains("Night"), "Windows protection");
        else
            Check(((int)File.GetUnixFileMode(saved) & 0x3f) == 0 && ((int)File.GetUnixFileMode(profile) & 0x3f) == 0,
                "private Linux permissions");

        Check(loaded.Remove("day") && loaded.Selected == "night", "remove unselected theme");
        Check(!library.Select("light") && library.Warning != null && library.Selected == "night" &&
            new ThemeLibrary(profile).Themes.Count == 1, "stale window cannot overwrite");
        Check(loaded.Remove("night") && loaded.Current == null && loaded.Selected == "system", "remove current theme");
        foreach (var id in new[] { "light", "dark", "system" })
            Check(loaded.Select(id) && new ThemeLibrary(profile).Selected == id, "built-in selection persists");
        Check(Directory.GetFileSystemEntries(profile).Length == 1, "no staging files");
        Check(File.ReadAllText(source) == single, "source remains untouched");

        byte[] corrupt = "bad data"u8.ToArray();
        File.WriteAllBytes(saved, corrupt);
        var broken = new ThemeLibrary(profile);
        Check(!loaded.Select("light") && broken.Warning != null && !broken.Select("dark") &&
            File.ReadAllBytes(saved).SequenceEqual(corrupt), "preserve unreadable profile");
        Console.WriteLine("PASS theme import, private profile, stale changes and removal");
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
