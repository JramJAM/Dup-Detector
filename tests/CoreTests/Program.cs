using DupDetector.Core;
using System.Diagnostics;

// Two 2x2 RGB PNGs differing by one shade of red. Equal lengths make a size-only match fail.
var red = Convert.FromHexString("89504e470d0a1a0a0000000d4948445200000002000000020802000000fdd49a7300000019494441547801010e00f1ff00ff0000ff000000ff0000ff00001fee03fd8a2e37dd0000000049454e44ae426082");
var similar = Convert.FromHexString("89504e470d0a1a0a0000000d4948445200000002000000020802000000fdd49a7300000019494441547801010e00f1ff00fe0000fe000000fe0000fe00001fce03f9e612ff9b0000000049454e44ae426082");
var epoch = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
var scratch = Directory.CreateTempSubdirectory("jam-dup-tests-");
var failures = 0;
var root = "";
try
{
    Run("file signatures and reserved recovery paths", () =>
    {
        var plan = Pair();
        Write("empty.jpg", bytes: []);
        Write("fake.png", bytes: new byte[red.Length]);
        Write("notes.txt");
        var result = Scan();
        Check(result.ImageCount == 2 && result.Groups.Count == 1 && result.Issues.Count == 2,
            "unrecognized files cannot be selected");
        CheckSuccess(Move(plan), 1);
        var folder = Path.GetDirectoryName(Recovery().Single().Path)!;
        var nested = Engine.Scan(folder, true, null, default);
        Check(nested.ImageCount == 0 && nested.Issues.Count > 0, "refuse direct scan of a recovery batch");
        Check(Engine.Scan(scratch.FullName, true, null, default).ImageCount == 1, "skip nested recovery");
    });

    Run("recursive scope, exact bytes and keeper rules", () =>
    {
        var first = Write("long name.png", 0);
        var shortest = Write("z.PNG", 1);
        var last = Write("album/renamed.png", 2);
        Write("almost.png", 0, similar);
        Write("notes.txt");
        var flat = Engine.Scan(root, false, null, default);
        Check(flat.ImageCount == 3 && flat.Groups.Single().Files.Count == 2, "flat scope");
        var scan = Scan();
        var group = scan.Groups.Single();
        Check(scan.Issues.Count == 0 && scan.ImageCount == 4, "recursive image count");
        Check(group.Files.Select(p => p.Path).ToHashSet().SetEquals([first, shortest, last]), "exact group");
        Check(group.Keeper(KeepRule.Oldest).Path == first, "oldest");
        Check(group.Keeper(KeepRule.Newest).Path == last, "newest");
        Check(group.Keeper(KeepRule.ShortestPath).Path == shortest, "shortest");
    });

    Run("manual subset, skipped group, conflicts and recovery", () =>
    {
        var chosen = Write("album/keep.png");
        var target = Write("album/remove.png");
        var spare = Write("leave.png");
        var skipped = Write("other.png", 0, similar);
        var other = Write("other2.png", 0, similar);
        var group = Scan().Groups.Single(g => g.Files.Count == 3);
        var result = Move(new(group.Files.Single(p => p.Path == chosen),
            [group.Files.Single(p => p.Path == target)]));
        CheckSuccess(result, 1);
        Check(!File.Exists(target) && new[] { chosen, spare, skipped, other }.All(File.Exists), "selection");
        var saved = Recovery().Single();
        Check(saved.OriginalPath == target && saved.Bytes == red.Length && IsRed(saved.Path), "saved bytes");
        Check(Scan().ImageCount == 4, "recovery excluded");
        Write("album/remove.png", 0, similar);
        CheckRejected(Engine.Restore(root, [saved], null, default));
        Check(File.ReadAllBytes(target).SequenceEqual(similar) && IsRed(saved.Path), "no overwrite");
        File.Delete(target);
        CheckSuccess(Engine.Restore(root, [saved], null, default), 1);
        Check(IsRed(target) && Recovery().Count == 0, "restored to original location");
    });

    Run("unattended cleanup, repeat and later arrivals", () =>
    {
        Write("a.png");
        Write("b.png");
        var newest = Write("c.png", 2);
        var unique = Write("similar.png", 0, similar);
        CheckSuccess(Auto(), 2);
        Check(IsRed(newest) && File.Exists(unique), "newest retained");
        Check(Scan().Groups.Count == 0 && Scan().ImageCount == 2, "repeat scan");
        CheckSuccess(Auto(), 0);
        var later = Write("d.png", 3);
        CheckSuccess(Auto(), 1);
        Check(IsRed(later) && !File.Exists(newest) && Recovery().Count == 3, "second pass");
        CheckSuccess(Engine.Restore(root, Recovery(), null, default), 3);
        Check(Scan().Groups.Single().Files.Count == 4, "restore across batches");
    });

    foreach (var keeper in new[] { true, false })
    {
        Run("same-size replacement of " + (keeper ? "keeper" : "target"), () =>
        {
            var plan = Pair();
            var changed = keeper ? plan.Keeper : plan.Targets.Single();
            File.WriteAllBytes(changed.Path, similar);
            File.SetLastWriteTimeUtc(changed.Path, changed.ModifiedUtc);
            CheckRejected(Move(plan));
            Check(Recovery().Count == 0 && File.Exists(plan.Keeper.Path) && File.Exists(plan.Targets.Single().Path),
                "changed pair must survive");
        });
    }

    Run("missing keeper and keeper selected for removal", () =>
    {
        var plan = Pair();
        CheckRejected(Move(new(plan.Keeper, [plan.Keeper])));
        Check(IsRed(plan.Keeper.Path), "keeper protected");
        File.Delete(plan.Keeper.Path);
        CheckRejected(Move(plan));
        Check(IsRed(plan.Targets.Single().Path), "last copy protected");
    });

    Run("outside target and forged restore path", () =>
    {
        var plan = Pair();
        var outside = Write("../outside.png");
        var external = plan.Targets.Single() with { Path = outside };
        CheckRejected(Move(new(plan.Keeper, [external])));
        Check(IsRed(outside), "outside target untouched");
        CheckSuccess(Move(plan), 1);
        var saved = Recovery().Single();
        var escaped = Path.Combine(scratch.FullName, "escaped.png");
        CheckRejected(Engine.Restore(root, [saved with { OriginalPath = escaped }], null, default));
        Check(!File.Exists(escaped) && IsRed(saved.Path), "outside restore rejected");
    });

    Run("cancellation preserves each pending operation", () =>
    {
        var plan = Pair();
        var token = new CancellationToken(true);
        try
        {
            var scan = Engine.Scan(root, true, null, token);
            Check(scan.Groups.Count == 0, "cancelled scan");
        }
        catch (OperationCanceledException) { }
        var move = Engine.Move(root, [plan], null, token);
        Check(move.Cancelled && move.Count == 0 && IsRed(plan.Targets.Single().Path), "cancelled move");
        CheckSuccess(Move(plan), 1);
        var saved = Recovery();
        var restore = Engine.Restore(root, saved, null, token);
        Check(restore.Cancelled && restore.Count == 0 && IsRed(saved.Single().Path), "cancelled restore");
    });

    Run("stop a batch and restore partial progress", () =>
    {
        var keeper = Write("keeper.png");
        var targets = new[] { Write("b.png", 1), Write("c.png", 2), Write("d.png", 3) };
        var group = Scan().Groups.Single();
        var plan = new Plan(group.Keeper(KeepRule.Oldest), group.Files.Where(p => p.Path != keeper).ToArray());
        using var stop = new CancellationTokenSource();
        var result = Engine.Move(root, [plan], _ =>
        {
            if (targets.Any(p => !File.Exists(p))) stop.Cancel();
        }, stop.Token);
        Check(result.Cancelled && result.Count is > 0 and < 3, "batch interrupted");
        Check(IsRed(keeper) && targets.Count(File.Exists) == targets.Length - result.Count, "remaining originals");
        var saved = Recovery();
        Check(saved.Count == result.Count && result.Bytes == result.Count * red.Length, "partial summary");
        CheckSuccess(Engine.Restore(root, saved, null, default), result.Count);
        Check(targets.All(IsRed), "all files recovered");
    });

    Run("unreadable file", () =>
    {
        var plan = Pair();
        var target = plan.Targets.Single().Path;
        void VerifyDenied()
        {
            var scan = Scan();
            Check(scan.Groups.Count == 0 && scan.Issues.Count > 0, "locked file reported");
            CheckRejected(Move(plan));
        }
        if (OperatingSystem.IsWindows())
        {
            using var locked = File.Open(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            VerifyDenied();
        }
        else
        {
            var permissions = File.GetUnixFileMode(target);
            try
            {
                File.SetUnixFileMode(target, UnixFileMode.None);
                try
                {
                    using var probe = File.OpenRead(target);
                    throw new SkipTest("This account bypasses Unix read permissions.");
                }
                catch (UnauthorizedAccessException) { VerifyDenied(); }
            }
            finally { File.SetUnixFileMode(target, permissions); }
        }
        Check(IsRed(target) && IsRed(plan.Keeper.Path), "locked pair untouched");
    });

    Run("conflicting plans protect all keepers", () =>
    {
        var plan = Pair();
        var other = plan.Targets.Single();
        CheckRejected(Engine.Move(root, [plan, new Plan(other, [plan.Keeper])], null, default));
        Check(IsRed(other.Path) && IsRed(plan.Keeper.Path), "both keepers protected");
    });

    Run("hard link added after scan", () =>
    {
        var plan = Pair();
        var target = plan.Targets.Single();
        var alias = Path.Combine(root, "hardlink.png");
        CreateLink(alias, target.Path, true);
        Check(Scan().Groups.Count == 0, "linked files excluded");
        CheckRejected(Move(plan));
        Check(IsRed(alias) && IsRed(target.Path), "hard links preserved");
    });

    Run("linked recovery directory", () =>
    {
        var plan = Pair();
        var outside = scratch.CreateSubdirectory("other-recovery").FullName;
        var link = Path.Combine(root, ".jam-dup-recovery");
        CreateLink(link, outside);
        try
        {
            CheckRejected(Move(plan));
            Check(!Directory.EnumerateFileSystemEntries(outside).Any(), "no outside writes");
            Check(IsRed(plan.Targets.Single().Path) && IsRed(plan.Keeper.Path), "originals remain");
            Check(Recovery().Count == 0, "linked recovery not enumerated");
        }
        finally { Directory.Delete(link); }
    });

    Run("directory link outside root", () =>
    {
        Write("inside.png");
        var original = Write("alias/photo.png", 1);
        var group = Scan().Groups.Single();
        var plan = new Plan(group.Keeper(KeepRule.Oldest), [group.Files.Single(p => p.Path == original)]);
        File.Delete(original);
        var link = Path.Combine(root, "alias");
        Directory.Delete(link);
        var outside = Write("../elsewhere/photo.png", 1);
        var dest = Path.GetDirectoryName(outside)!;
        CreateLink(link, dest);
        if (!OperatingSystem.IsWindows())
            File.CreateSymbolicLink(Path.Combine(root, "linked.png"), outside);
        try
        {
            Check(Scan().Groups.Count == 0 && Scan().ImageCount == 1, "linked directory excluded");
            CheckRejected(Move(plan));
            Check(IsRed(outside), "linked file untouched");
        }
        finally { Directory.Delete(link); }
    });
}
finally { scratch.Delete(true); }
return failures == 0 ? 0 : 1;

static void CreateLink(string link, string dest, bool hard = false)
{
    if (!OperatingSystem.IsWindows() && !hard)
    {
        Directory.CreateSymbolicLink(link, dest);
        return;
    }
    var info = new ProcessStartInfo(OperatingSystem.IsWindows() ? "powershell.exe" : "ln")
    {
        UseShellExecute = false, CreateNoWindow = true
    };
    if (OperatingSystem.IsWindows())
    {
        info.Environment["JAM_TEST_LINK"] = link;
        info.Environment["JAM_TEST_DEST"] = dest;
        info.Environment["JAM_TEST_TYPE"] = hard ? "HardLink" : "Junction";
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add("New-Item -ItemType $env:JAM_TEST_TYPE -Path $env:JAM_TEST_LINK -Target $env:JAM_TEST_DEST -ErrorAction Stop | Out-Null");
    }
    else
    {
        info.ArgumentList.Add(dest);
        info.ArgumentList.Add(link);
    }
    using var process = Process.Start(info)!;
    process.WaitForExit();
    Check(process.ExitCode == 0, "link creation");
}

void Run(string name, Action test)
{
    root = scratch.CreateSubdirectory(Guid.NewGuid().ToString("N")).FullName;
    try { test(); Console.WriteLine($"PASS {name}"); }
    catch (SkipTest ex) { Console.WriteLine($"SKIP {name} {ex.Message}"); }
    catch (Exception ex) { failures++; Console.Error.WriteLine($"FAIL {name} ({ex.GetType().Name})"); }
}

string Write(string relative, int day = 0, byte[]? bytes = null)
{
    var path = Path.GetFullPath(relative, root);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, bytes ?? red);
    File.SetLastWriteTimeUtc(path, epoch.AddDays(day));
    return path;
}

bool IsRed(string path) => File.ReadAllBytes(path).SequenceEqual(red);
ScanResult Scan() => Engine.Scan(root, true, null, default);
ChangeResult Move(Plan plan) => Engine.Move(root, [plan], null, default);
IReadOnlyList<SavedPhoto> Recovery() => Engine.ListRecovery(root, default).Items;

Plan Pair()
{
    Write("first.png");
    Write("second.png");
    var group = Scan().Groups.Single();
    var keeper = group.Keeper(KeepRule.Oldest);
    Check(keeper.Path == Path.Combine(root, "first.png"), "deterministic tie");
    return new(keeper, group.Files.Where(p => p != keeper).ToArray());
}

ChangeResult Auto()
{
    var plans = Scan().Groups.Select(g =>
    {
        var keeper = g.Keeper(KeepRule.Newest);
        return new Plan(keeper, g.Files.Where(p => p != keeper).ToArray());
    }).ToArray();
    return Engine.Move(root, plans, null, default);
}

void CheckSuccess(ChangeResult result, int count) =>
    Check(!result.Cancelled && result.Count == count && result.Bytes == count * red.Length && result.Issues.Count == 0,
        $"expected {count} changes, got {result.Count} ({result.Bytes} bytes) {string.Join(", ", result.Issues)}");

static void CheckRejected(ChangeResult result) =>
    Check(result.Count == 0 && result.Bytes == 0 && result.Issues.Count > 0, "expected rejection with issue");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class SkipTest(string reason) : Exception(reason);
