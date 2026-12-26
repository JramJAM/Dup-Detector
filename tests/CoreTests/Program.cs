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

    Run("automatic session refuses a replacement folder at the same path", () =>
    {
        var verify = Engine.PinFolder(root);
        verify();
        Directory.Move(root, root + "-original");
        Directory.CreateDirectory(root);
        var newPhoto = Write("new.png");
        bool blocked = false;
        try { verify(); }
        catch (IOException) { blocked = true; }
        Check(blocked && IsRed(newPhoto), "folder identity changed");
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

    if (OperatingSystem.IsLinux())
    {
        Run("Linux case-sensitive names and literal path characters survive recovery", () =>
        {
            var original = Write(@"Album #1/été %20\photo.png", 1);
            var other = Write(@"Album #1/été %20\PHOTO.png", 2);
            var nested = Write("Album #1/été %20/photo.png", 3);
            var group = Scan().Groups.Single();
            Check(group.Files.Select(p => p.Path).ToHashSet().SetEquals([original, other, nested]),
                "distinct paths in the same group");
            CheckSuccess(Auto(), 2);
            Check(!File.Exists(original) && !File.Exists(other) && IsRed(nested), "keep only newest");
            var saved = Recovery();
            Check(saved.Select(p => p.OriginalPath).ToHashSet().SetEquals([original, other]), "saved paths");
            CheckSuccess(Engine.Restore(root, saved, null, default), 2);
            Check(IsRed(original) && IsRed(other) && IsRed(nested), "restore exact names");
        });
    }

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

    Run("permanent deletion respects manual selection and skipped groups", () =>
    {
        var keeper = Write("chosen.png", 1);
        var target = Write("album/selected.png", 2);
        var unselected = Write("unselected.png");
        var skipped = Write("skipped.png", 0, similar);
        var other = Write("another.png", 0, similar);
        var group = Scan().Groups.Single(g => g.Files.Count == 3);
        var plan = new Plan(group.Files.Single(p => p.Path == keeper), [group.Files.Single(p => p.Path == target)]);
        CheckSuccess(Engine.DeletePermanently(root, [plan], null, default), 1);
        Check(!File.Exists(target) && IsRed(keeper) && IsRed(unselected), "only selected copy deleted");
        Check(new[] { skipped, other }.All(path => File.ReadAllBytes(path).SequenceEqual(similar)), "skipped group");
        CheckNoRecovery();
    });

    Run("automatic permanent deletion repeats safely and handles new arrivals", () =>
    {
        var first = Write("first.png");
        var second = Write("album/second.png", 1);
        var newest = Write("newest.png", 2);
        var unique = Write("unique.png", 0, similar);
        CheckSuccess(Auto(permanent: true), 2);
        Check(!File.Exists(first) && !File.Exists(second) && IsRed(newest), "newest retained");
        CheckSuccess(Auto(permanent: true), 0);
        var later = Write("later.png", 3);
        CheckSuccess(Auto(permanent: true), 1);
        CheckSuccess(Auto(permanent: true), 0);
        Check(!File.Exists(newest) && IsRed(later) && File.ReadAllBytes(unique).SequenceEqual(similar),
            "newest rule reapplied to current images");
        CheckNoRecovery();
    });

    Run("permanent deletion cannot target or empty existing recovery", () =>
    {
        var plan = Pair();
        CheckSuccess(Move(plan), 1);
        var saved = Recovery().Single();
        // Preserve the original identity and timestamps so the location itself must be rejected.
        var forged = plan.Targets.Single() with { Path = saved.Path };
        CheckRejected(Engine.DeletePermanently(root, [new Plan(plan.Keeper, [forged])], null, default));
        var extra = Write("later.png", -1);
        CheckSuccess(Auto(permanent: true), 1);
        Check(!File.Exists(extra) && IsRed(plan.Keeper.Path) && IsRed(saved.Path), "recovery preserved");
        CheckSuccess(Engine.Restore(root, Recovery(), null, default), 1);
        Check(IsRed(saved.OriginalPath), "recovery still usable");
    });

    Run("failed recovery write never falls back to permanent deletion", () =>
    {
        var plan = Pair();
        var obstacle = Write(".jam-dup-recovery", bytes: similar);
        CheckRejected(Move(plan));
        Check(IsRed(plan.Keeper.Path) && IsRed(plan.Targets.Single().Path), "no fallback");
        Check(File.ReadAllBytes(obstacle).SequenceEqual(similar), "obstruction unchanged");
    });

    foreach (var keeper in new[] { true, false })
    {
        Run("same-size replacement of " + (keeper ? "keeper" : "target"), () =>
        {
            var plan = Pair();
            var changed = keeper ? plan.Keeper : plan.Targets.Single();
            File.WriteAllBytes(changed.Path, similar);
            File.SetLastWriteTimeUtc(changed.Path, changed.ModifiedUtc);
            CheckBothRejected(plan);
            Check(Recovery().Count == 0 && File.Exists(plan.Keeper.Path) && File.Exists(plan.Targets.Single().Path),
                "changed pair must survive");
        });
    }

    Run("missing keeper and keeper selected for removal", () =>
    {
        var plan = Pair();
        CheckBothRejected(new(plan.Keeper, [plan.Keeper]));
        Check(IsRed(plan.Keeper.Path), "keeper protected");
        File.Delete(plan.Keeper.Path);
        CheckBothRejected(plan);
        Check(IsRed(plan.Targets.Single().Path), "last copy protected");
    });

    Run("outside target and forged restore path", () =>
    {
        var plan = Pair();
        var outside = Path.Combine(scratch.FullName, "outside.png");
        File.Move(plan.Targets.Single().Path, outside);
        var external = plan.Targets.Single() with { Path = outside };
        CheckBothRejected(new(plan.Keeper, [external]));
        Check(IsRed(outside), "outside target untouched");
        File.Move(outside, plan.Targets.Single().Path);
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
        var delete = Engine.DeletePermanently(root, [plan], null, token);
        Check(delete.Cancelled && delete.Count == 0 && delete.Bytes == 0 && IsRed(plan.Targets.Single().Path),
            "cancelled deletion");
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

    Run("stop permanent deletion after the first copy", () =>
    {
        var keeper = Write("keeper.png");
        var targets = new[] { Write("b.png", 1), Write("c.png", 2), Write("d.png", 3) };
        var group = Scan().Groups.Single();
        var plan = new Plan(group.Keeper(KeepRule.Oldest), group.Files.Where(p => p.Path != keeper).ToArray());
        using var stop = new CancellationTokenSource();
        var result = Engine.DeletePermanently(root, [plan], _ =>
        {
            if (targets.Any(p => !File.Exists(p))) stop.Cancel();
        }, stop.Token);
        Check(result.Cancelled && result.Count == 1 && result.Bytes == red.Length, "accurate partial count");
        Check(IsRed(keeper) && targets.Count(File.Exists) == 2, "pending targets untouched");
        CheckNoRecovery();
    });

    Run("unreadable file", () =>
    {
        var plan = Pair();
        var target = plan.Targets.Single().Path;
        void VerifyDenied()
        {
            var scan = Scan();
            Check(scan.Groups.Count == 0 && scan.Issues.Count > 0, "locked file reported");
            CheckBothRejected(plan);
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
        CheckRejected(Engine.DeletePermanently(root, [plan, new Plan(other, [plan.Keeper])], null, default));
        Check(IsRed(other.Path) && IsRed(plan.Keeper.Path), "both keepers protected");
    });

    Run("hard link added after scan", () =>
    {
        var plan = Pair();
        var target = plan.Targets.Single();
        var alias = Path.Combine(root, "hardlink.png");
        CreateLink(alias, target.Path, true);
        Check(Scan().Groups.Count == 0, "linked files excluded");
        CheckBothRejected(plan);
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
        var link = Path.Combine(root, "alias");
        var dest = Path.Combine(scratch.FullName, "elsewhere");
        Directory.Move(link, dest);
        var outside = Path.Combine(dest, "photo.png");
        CreateLink(link, dest);
        if (!OperatingSystem.IsWindows())
            File.CreateSymbolicLink(Path.Combine(root, "linked.png"), outside);
        try
        {
            Check(Scan().Groups.Count == 0 && Scan().ImageCount == 1, "linked directory excluded");
            CheckBothRejected(plan);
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
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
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
    // Native tools may include the temporary profile path in diagnostics.
    process.StandardError.ReadToEnd();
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

ChangeResult Auto(bool permanent = false)
{
    var plans = Scan().Groups.Select(g =>
    {
        var keeper = g.Keeper(KeepRule.Newest);
        return new Plan(keeper, g.Files.Where(p => p != keeper).ToArray());
    }).ToArray();
    return permanent ? Engine.DeletePermanently(root, plans, null, default) : Engine.Move(root, plans, null, default);
}

void CheckNoRecovery()
{
    Check(!Path.Exists(Path.Combine(root, ".jam-dup-recovery")) && Recovery().Count == 0,
        "permanent deletion must not create recovery files");
}

void CheckBothRejected(Plan plan)
{
    CheckRejected(Move(plan));
    CheckRejected(Engine.DeletePermanently(root, [plan], null, default));
}

void CheckSuccess(ChangeResult result, int count) =>
    Check(!result.Cancelled && result.Count == count && result.Bytes == count * red.Length && result.Issues.Count == 0,
        $"expected {count} changes, got {result.Count} ({result.Bytes} bytes), {result.Issues.Count} issues");

static void CheckRejected(ChangeResult result) =>
    Check(result.Count == 0 && result.Bytes == 0 && result.Issues.Count > 0, "expected rejection with issue");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class SkipTest(string reason) : Exception(reason);
