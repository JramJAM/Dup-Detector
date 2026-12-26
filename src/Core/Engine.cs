using System.Buffers;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace DupDetector.Core;

public enum KeepRule { Oldest, Newest, ShortestPath, BestQuality }

public record Photo(string Path, long Bytes, DateTime ModifiedUtc, string Digest)
{
    internal FileId? Id { get; init; }
    public PictureInfo? Info { get; internal init; }
}

public partial record MatchGroup(IReadOnlyList<Photo> Files)
{
    public bool Visual { get; internal init; }
    public bool ReviewOnly { get; internal init; }
    private IReadOnlyList<Photo>? Confirmed { get; init; }

    internal static MatchGroup Scanned(IEnumerable<Photo> photos, bool visual = false, bool reviewOnly = false)
    {
        var files = Array.AsReadOnly(photos.ToArray());
        return new(files) { Confirmed = files, Visual = visual, ReviewOnly = reviewOnly };
    }

    public Plan CreatePlan(Photo keeper, IReadOnlyList<Photo> targets, bool automatic = false)
    {
        if (Confirmed == null || !ReferenceEquals(Files, Confirmed))
            throw new InvalidOperationException("Choose files from the original scan.");
        if (automatic && ReviewOnly)
            throw new InvalidOperationException("This match requires manual review.");

        var members = new HashSet<Photo>(Files, ReferenceEqualityComparer.Instance);
        var selected = Array.AsReadOnly(targets.ToArray());
        if (!members.Remove(keeper) || selected.Any(p => !members.Remove(p)))
            throw new ArgumentException("Choose one keeper and distinct extra copies from this group.");
        return new(keeper, selected) { Approval = new(keeper, selected, Visual, automatic) };
    }
}

// A public Plan constructor retains exact-only compatibility. Only a scanned
// group can approve different file contents, and only for the exact selection.
internal sealed record Selection(Photo Keeper, IReadOnlyList<Photo> Targets, bool Visual, bool Automatic);

public record Plan(Photo Keeper, IReadOnlyList<Photo> Targets)
{
    internal Selection? Approval { get; init; }
}
public record ScanResult(IReadOnlyList<MatchGroup> Groups, int ImageCount, IReadOnlyList<string> Issues);
public record ChangeResult(int Count, long Bytes, IReadOnlyList<string> Issues, bool Cancelled);
public record SavedPhoto(string Path, string OriginalPath, long Bytes)
{
    internal Photo? Snapshot { get; init; }
}
public record RecoveryResult(IReadOnlyList<SavedPhoto> Items, IReadOnlyList<string> Issues);

public static partial class Engine
{
    private const int BlockSize = 128 * 1024;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff",
        ".webp", ".heic", ".heif", ".avif"
    };

    private static bool IsImage(FileStream stream)
    {
        Span<byte> b = stackalloc byte[12];
        if (stream.ReadAtLeast(b, b.Length, false) < b.Length) return false;
        stream.Position = 0;
        return (b[0] == 0xff && b[1] == 0xd8 && b[2] == 0xff) ||
            (b[0] == 0x89 && b[1..].StartsWith("PNG\r\n\x1a\n"u8)) ||
            b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8) || b.StartsWith("BM"u8) ||
            b.StartsWith("II*\0"u8) || b.StartsWith("MM\0*"u8) ||
            (b.StartsWith("RIFF"u8) && b[8..].SequenceEqual("WEBP"u8)) ||
            (b[4..8].SequenceEqual("ftyp"u8) &&
                System.Text.Encoding.ASCII.GetString(b[8..]) is "avif" or "avis" or "heic" or "heix"
                    or "mif1" or "msf1" or "hevc" or "hevx");
    }

    private static bool Recoverable(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or EntryPointNotFoundException
        or System.Security.SecurityException;

    private static Photo Inspect(SafeFileHandle directory, string path)
    {
        using var file = Native.Read(directory, path);
        if (!Extensions.Contains(Path.GetExtension(path)) || !IsImage(file))
            throw new IOException("Unrecognized image header or file type.");
        return new(path, file.Length, File.GetLastWriteTimeUtc(file.SafeFileHandle), "")
        {
            Id = Native.Identity(file.SafeFileHandle)
        };
    }

    private static void Check(FileStream file, Photo expected)
    {
        var id = Native.Identity(file.SafeFileHandle);
        if ((expected.Id.HasValue && id != expected.Id.Value) || file.Length != expected.Bytes ||
            File.GetLastWriteTimeUtc(file.SafeFileHandle) != expected.ModifiedUtc)
            throw new IOException($"File changed since review ({expected.Path})");
    }

    private static FileStream Open(SafeFileHandle directory, Photo photo, bool forRename = false)
    {
        var file = Native.Read(directory, photo.Path, forRename);
        try
        {
            Check(file, photo);
            if (!Extensions.Contains(Path.GetExtension(photo.Path)) || !IsImage(file))
                throw new IOException("Unrecognized image header or file type.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    public static Stream OpenPreview(string root, Photo file)
    {
        root = Paths.Root(root);
        Paths.Relative(root, file.Path);
        using var paths = new Paths();
        return Open(paths.Hold(Path.GetDirectoryName(file.Path)!), file);
    }

    // A digest only narrows the candidates. Compare complete contents before
    // showing a match, then compare again AND verify the digest at move time.
    private static string Compare(Photo first, FileStream a, Photo? second, FileStream? b,
        bool hash, CancellationToken token)
    {
        if (second != null && first.Bytes != second.Bytes) throw new IOException("File sizes differ.");
        using var digest = hash ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        byte[] left = ArrayPool<byte>.Shared.Rent(BlockSize);
        byte[]? right = b == null ? null : ArrayPool<byte>.Shared.Rent(BlockSize);
        try
        {
            for (long remaining = first.Bytes; remaining > 0;)
            {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(BlockSize, remaining);
                a.ReadExactly(left, 0, count);
                if (b != null)
                {
                    b.ReadExactly(right!, 0, count);
                    if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count)))
                        throw new IOException("Contents differ. Both files have been kept.");
                }
                digest?.AppendData(left, 0, count);
                remaining -= count;
            }
            Check(a, first);
            if (b != null) Check(b, second!);
            return digest == null ? "" : Convert.ToHexString(digest.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(left);
            if (right != null) ArrayPool<byte>.Shared.Return(right);
        }
    }

    private static void Walk(string start, bool recursive, List<string> issues, CancellationToken token,
        Action<SafeFileHandle, string> visit, Action<string>? progress)
    {
        var todo = new Stack<string>();
        todo.Push(start);
        while (todo.TryPop(out string? dir))
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke($"Checking {dir}");
            try
            {
                using var paths = new Paths();
                var directory = paths.Hold(dir);
                foreach (var path in Directory.EnumerateFileSystemEntries(dir))
                {
                    token.ThrowIfCancellationRequested();
                    if (Paths.IsVault(Path.GetFileName(path))) continue;
                    try
                    {
                        var flags = File.GetAttributes(path);
                        if ((flags & FileAttributes.ReparsePoint) != 0)
                            issues.Add($"Skipped link or junction ({path})");
                        else if ((flags & FileAttributes.Directory) != 0)
                        {
                            if (recursive) todo.Push(path);
                        }
                        else if (Extensions.Contains(Path.GetExtension(path))) visit(directory, path);
                    }
                    catch (Exception e) when (Recoverable(e)) { issues.Add($"{path} — {e.Message}"); }
                }
            }
            catch (Exception e) when (Recoverable(e)) { issues.Add($"{dir} — {e.Message}"); }
        }
    }

    public static ScanResult Scan(string root, bool recursive, Action<string>? progress, CancellationToken token,
        bool visual = false)
    {
        token.ThrowIfCancellationRequested();
        var issues = new List<string>();
        var photos = new List<Photo>();
        try
        {
            root = Paths.Root(root);
            Walk(root, recursive, issues, token, (directory, path) =>
            {
                Paths.Relative(root, path);
                photos.Add(Inspect(directory, path));
            }, progress);
        }
        catch (Exception e) when (Recoverable(e)) { issues.Add(e.Message); }
        var hashed = new List<Photo>();
        foreach (var bucket in photos.GroupBy(p => p.Bytes).Where(g => visual || g.Count() > 1))
        {
            foreach (var p in bucket)
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke($"Reading {p.Path}");
                try
                {
                    using var paths = new Paths();
                    using var file = Open(paths.Hold(Path.GetDirectoryName(p.Path)!), p);
                    hashed.Add(p with { Digest = Compare(p, file, null, null, true, token) });
                }
                catch (Exception e) when (Recoverable(e)) { issues.Add($"{p.Path} — {e.Message}"); }
            }
        }

        var exact = new List<List<Photo>>();
        foreach (var bucket in hashed.OrderBy(p => p.Path, StringComparer.Ordinal)
                     .GroupBy(p => (p.Bytes, p.Digest)).Where(g => visual || g.Count() > 1))
        {
            token.ThrowIfCancellationRequested();
            var first = bucket.First();
            var matches = new List<Photo> { first };
            foreach (var other in bucket.Skip(1))
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke($"Verifying {other.Path}");
                try
                {
                    using var paths = new Paths();
                    using var a = Open(paths.Hold(Path.GetDirectoryName(first.Path)!), first);
                    using var b = Open(paths.Hold(Path.GetDirectoryName(other.Path)!), other);
                    Compare(first, a, other, b, false, token);
                    matches.Add(other);
                }
                catch (Exception e) when (Recoverable(e)) { issues.Add($"{other.Path} — {e.Message}"); }
            }
            if (visual || matches.Count > 1) exact.Add(matches);
        }
        var groups = visual
            ? VisualGroups(exact, issues, progress, token)
            : exact.Select(files => MatchGroup.Scanned(files)).ToList();
        token.ThrowIfCancellationRequested();
        return new(groups, photos.Count, issues);
    }
}
