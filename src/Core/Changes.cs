namespace DupDetector.Core;

public static partial class Engine
{
    public static Action PinFolder(string root)
    {
        string folder = Paths.Root(root);
        FileId Current()
        {
            using var paths = new Paths();
            return Native.DirectoryId(paths.Hold(folder));
        }
        var original = Current();
        return () =>
        {
            if (Current() != original)
                throw new IOException("The chosen folder was replaced. Select the folder again.");
        };
    }

    public static RecoveryResult ListRecovery(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var issues = new List<string>();
        var items = new List<SavedPhoto>();
        try
        {
            root = Paths.Root(root);
            using var paths = new Paths();
            paths.Hold(root);
            string vault = Path.Combine(root, Paths.Vault);
            try { _ = File.GetAttributes(vault); }
            catch (FileNotFoundException) { return new(items, issues); }
            catch (DirectoryNotFoundException) { return new(items, issues); }
            Walk(vault, true, issues, token, (directory, path) =>
            {
                string original = Paths.Original(root, path);
                var photo = Inspect(directory, path);
                items.Add(new(path, original, photo.Bytes) { Snapshot = photo });
            }, null);
        }
        catch (Exception e) when (Recoverable(e)) { issues.Add(e.Message); }
        token.ThrowIfCancellationRequested();
        return new(items.OrderBy(p => p.OriginalPath, StringComparer.Ordinal)
            .ThenBy(p => p.Path, StringComparer.Ordinal).ToList(), issues);
    }

    public static ChangeResult Move(string root, IReadOnlyList<Plan> plans,
        Action<string>? progress, CancellationToken token) =>
        RemoveDuplicates(root, plans, progress, token, permanent: false);

    public static ChangeResult DeletePermanently(string root, IReadOnlyList<Plan> plans,
        Action<string>? progress, CancellationToken token) =>
        RemoveDuplicates(root, plans, progress, token, permanent: true);

    private static ChangeResult RemoveDuplicates(string root, IReadOnlyList<Plan> plans,
        Action<string>? progress, CancellationToken token, bool permanent)
    {
        if (token.IsCancellationRequested) return new(0, 0, [], true);
        plans = plans.Select(p => p.Approval == null ? new Plan(p.Keeper, p.Targets.ToArray()) : p).ToArray();
        if (plans.Any(p => p.Approval is { } a &&
                (!ReferenceEquals(a.Keeper, p.Keeper) || !ReferenceEquals(a.Targets, p.Targets))))
            return new(0, 0, ["The selected files changed. Review the matching group again."], false);
        var protectedPaths = plans.Select(plan => plan.Keeper.Path).ToHashSet(Paths.Comparer);
        var protectedIds = plans.Select(plan => plan.Keeper.Id).OfType<FileId>().ToHashSet();
        string batch = Guid.NewGuid().ToString("N");
        var changes = plans.SelectMany(plan => plan.Targets,
            (plan, target) => (plan.Keeper, Target: target, plan.Approval));

        var warnings = new List<string>();
        var result = Apply(root, changes, item => item.Target.Path, (folder, item) =>
        {
            var (keeper, target, approval) = item;
            Paths.Relative(folder, keeper.Path);
            string relative = Paths.Relative(folder, target.Path);
            if (protectedPaths.Contains(target.Path) || (target.Id.HasValue && protectedIds.Contains(target.Id.Value)))
                throw new IOException("A selected keeper cannot be removed.");
            bool exact = keeper.Bytes == target.Bytes && keeper.Digest == target.Digest;
            if (keeper.Id == null || target.Id == null || (!exact && approval?.Visual != true))
                throw new IOException("Files were not scanned as a matching pair.");

            using var paths = new Paths();
            var keptDir = paths.Hold(Path.GetDirectoryName(keeper.Path)!);
            var source = paths.Hold(Path.GetDirectoryName(target.Path)!);
            using var keptFile = Open(keptDir, keeper);
            using var movedFile = Open(source, target, true);
            var keptId = Native.Identity(keptFile.SafeFileHandle);
            var movedId = Native.Identity(movedFile.SafeFileHandle);
            if (keptId == movedId || protectedIds.Contains(movedId))
                throw new IOException("A selected keeper cannot be removed.");

            var keeperStamp = Native.ChangeStamp(keptFile.SafeFileHandle);
            (long, uint) targetStamp = default;
            void CheckVersions()
            {
                paths.Validate();
                if (Native.ChangeStamp(keptFile.SafeFileHandle) != keeperStamp ||
                    Native.ChangeStamp(movedFile.SafeFileHandle) != targetStamp)
                    throw new IOException("Contents changed since the scan.");
                Native.CheckPath(keptDir, keeper.Path, keptId);
                token.ThrowIfCancellationRequested();
            }

            void Verify()
            {
                // Linux staging renames the target and changes its ctime. Each
                // pass re-reads both files and checks stability through the pass.
                targetStamp = Native.ChangeStamp(movedFile.SafeFileHandle);
                keptFile.Position = movedFile.Position = 0;
                if (exact)
                {
                    // Each block must be equal, so the verified digest covers both files.
                    if (Compare(keeper, keptFile, target, movedFile, true, token) != keeper.Digest)
                        throw new IOException("Contents changed since the scan.");
                }
                else
                {
                    if (Compare(keeper, keptFile, null, null, true, token) != keeper.Digest ||
                        Compare(target, movedFile, null, null, true, token) != target.Digest)
                        throw new IOException("Contents changed since the scan.");
                    keptFile.Position = movedFile.Position = 0;
                    var verdict = Vision.Compare(keptFile, movedFile, token);
                    if (verdict != VisualVerdict.Strong && (approval!.Automatic || verdict != VisualVerdict.Review))
                        throw new IOException("Visual match could not be confirmed. Review the files again.");
                    Check(keptFile, keeper);
                    Check(movedFile, target);
                }
                CheckVersions();
            }

            Verify();
            if (permanent)
            {
                Native.Delete(movedFile, source, target.Path, movedId, Verify, warnings);
                return target.Bytes;
            }

            token.ThrowIfCancellationRequested();
            string output = Path.Combine(folder, Paths.Vault, batch, relative);
            var destination = paths.Hold(Path.GetDirectoryName(output)!, create: true);
            Check(keptFile, keeper);
            Check(movedFile, target);
            CheckVersions();
            Native.Rename(movedFile, source, destination, target.Path, output, movedId);
            return target.Bytes;
        }, permanent ? "Deleting permanently" : "Moving to recovery", progress, token);
        return warnings.Count == 0 ? result : result with { Issues = [.. result.Issues, .. warnings] };
    }

    public static ChangeResult Restore(string root, IReadOnlyList<SavedPhoto> items,
        Action<string>? progress, CancellationToken token)
    {
        return Apply(root, items, item => item.Path, (folder, item) =>
        {
            string output = Paths.Original(folder, item.Path);
            if (output != item.OriginalPath || item.Snapshot == null || item.Snapshot.Path != item.Path ||
                item.Bytes != item.Snapshot.Bytes)
                throw new IOException("Invalid recovery entry. Refresh the recovery list.");
            using var paths = new Paths();
            var source = paths.Hold(Path.GetDirectoryName(item.Path)!);
            using var file = Open(source, item.Snapshot, true);
            var destination = paths.Hold(Path.GetDirectoryName(output)!, create: true);
            if (File.Exists(output) || Directory.Exists(output))
                throw new IOException($"Original path is occupied. Nothing was overwritten ({output})");
            Check(file, item.Snapshot);
            token.ThrowIfCancellationRequested();
            Native.Rename(file, source, destination, item.Path, output, Native.Identity(file.SafeFileHandle));
            return item.Bytes;
        }, "Restoring", progress, token);
    }

    private static ChangeResult Apply<T>(string root, IEnumerable<T> items, Func<T, string> path,
        Func<string, T, long> change, string action, Action<string>? progress, CancellationToken token)
    {
        var issues = new List<string>();
        int count = 0;
        long bytes = 0;
        try
        {
            token.ThrowIfCancellationRequested();
            root = Paths.Root(root);
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                string current = path(item);
                progress?.Invoke($"{action} — {current}");
                token.ThrowIfCancellationRequested();
                try
                {
                    bytes += change(root, item);
                    count++;
                }
                catch (Exception e) when (Recoverable(e)) { issues.Add($"{current} — {e.Message}"); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) when (Recoverable(e)) { issues.Add(e.Message); }
        return new(count, bytes, issues, token.IsCancellationRequested);
    }
}
