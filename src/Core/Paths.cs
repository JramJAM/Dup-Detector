using Microsoft.Win32.SafeHandles;

namespace DupDetector.Core;

// Hold all ancestors open through each change. Refuse links even above the
// chosen folder. Create missing recovery or restore parents one level at a time.
internal sealed class Paths : IDisposable
{
    internal const string Vault = ".jam-dup-recovery";
    internal static readonly StringComparer Comparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, SafeFileHandle> directories = new(StringComparer.Ordinal);

    internal static string Root(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (OperatingSystem.IsWindows() && (full.StartsWith(@"\\?\") || full.StartsWith(@"\\.\")))
            throw new IOException("Please choose a normal folder path.");
        RejectVault(full);
        return full;
    }

    internal static void RejectVault(string path)
    {
        foreach (var part in path.Split(Path.DirectorySeparatorChar))
            if (IsVault(part)) throw new IOException("Recovery folders cannot be scanned or used as originals.");
    }

    internal static bool IsVault(string name) =>
        name.TrimEnd(' ', '.').Equals(Vault, StringComparison.OrdinalIgnoreCase);

    internal static string Relative(string root, string path, bool inRecovery = false)
    {
        if (!Path.IsPathFullyQualified(path) || !StringComparer.Ordinal.Equals(Path.GetFullPath(path), path))
            throw new IOException("Invalid absolute file path.");
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == "." || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            !StringComparer.Ordinal.Equals(Path.Combine(root, relative), path))
            throw new IOException("File outside the chosen folder.");
        if (!inRecovery) RejectVault(relative);
        if (OperatingSystem.IsWindows() && (relative.Contains(':') || relative.Split('\\').Any(p => p.EndsWith(' ') || p.EndsWith('.'))))
            throw new IOException("Unsupported file name.");
        return relative;
    }

    internal static string Original(string root, string path)
    {
        var relative = Relative(Path.Combine(root, Vault), path, true);
        int separator = relative.IndexOf(Path.DirectorySeparatorChar);
        if (separator < 0 || !Guid.TryParseExact(relative[..separator], "N", out _))
            throw new IOException("Unrecognized recovery entry.");
        var original = Path.Combine(root, relative[(separator + 1)..]);
        Relative(root, original);
        return original;
    }

    internal SafeFileHandle Hold(string directory, bool create = false)
    {
        if (directories.TryGetValue(directory, out var handle)) return handle;
        var parent = Path.GetDirectoryName(directory);
        var parentHandle = parent == null ? null : Hold(parent, create);
        handle = Native.DirectoryHandle(directory, parentHandle, create);
        directories.Add(directory, handle);
        return handle;
    }

    public void Dispose()
    {
        foreach (var handle in directories.Values) handle.Dispose();
    }
}
