namespace DupDetector.Core;

public static partial class Engine
{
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
        Action<string>? progress, CancellationToken token)
    {
        var protectedPaths = plans.Select(plan => plan.Keeper.Path).ToHashSet(Paths.Comparer);
        var protectedIds = plans.Select(plan => plan.Keeper.Id).OfType<FileId>().ToHashSet();
        string batch = Guid.NewGuid().ToString("N");
        var changes = plans.SelectMany(plan => plan.Targets, (plan, target) => (plan.Keeper, Target: target));

        return Apply(root, changes, item => item.Target.Path, (folder, item) =>
        {
            var (keeper, target) = item;
            Paths.Relative(folder, keeper.Path);
            string relative = Paths.Relative(folder, target.Path);
            if (protectedPaths.Contains(target.Path) || (target.Id.HasValue && protectedIds.Contains(target.Id.Value)))
                throw new IOException("A selected keeper cannot be moved.");
            if (keeper.Bytes != target.Bytes || keeper.Digest != target.Digest)
                throw new IOException("Files were not scanned as a matching pair.");

            using var paths = new Paths();
            var keptDir = paths.Hold(Path.GetDirectoryName(keeper.Path)!);
            var source = paths.Hold(Path.GetDirectoryName(target.Path)!);
            using var keptFile = Open(keptDir, keeper);
            using var movedFile = Open(source, target, true);
            var keptId = Native.Identity(keptFile.SafeFileHandle);
            var movedId = Native.Identity(movedFile.SafeFileHandle);
            if (keptId == movedId || protectedIds.Contains(movedId))
                throw new IOException("A selected keeper cannot be moved.");
            var digest = Compare(keeper, keptFile, target, movedFile, true, token);
            if (digest != keeper.Digest) throw new IOException("Contents changed since the scan.");

            token.ThrowIfCancellationRequested();
            string output = Path.Combine(folder, Paths.Vault, batch, relative);
            var destination = paths.Hold(Path.GetDirectoryName(output)!, create: true);
            Check(keptFile, keeper);
            Check(movedFile, target);
            Native.CheckPath(keptDir, keeper.Path, keptId);
            token.ThrowIfCancellationRequested();
            Native.Rename(movedFile, source, destination, target.Path, output, movedId);
            return target.Bytes;
        }, "Moving to recovery", progress, token);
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
