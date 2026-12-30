using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DupDetector.Core;
using Microsoft.Win32.SafeHandles;

namespace DupDetector;

internal sealed class ThemeProfile
{
    private const int MaxBytes = ThemeFile.MaxBytes;
    internal const string Preference = "appearance-v1.dat";
    internal const string Personal = "User Themes.json";
    private readonly string fileName;
    private bool Protect => OperatingSystem.IsWindows() && fileName == Preference;
    internal string FilePath => Path.Combine(directory, fileName);
    private readonly string directory;
    private byte[]? original;

    internal ThemeProfile(string directory, string fileName)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new DirectoryNotFoundException();
        if (Path.GetFileName(fileName) != fileName || string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException(nameof(fileName));
        this.fileName = fileName;
        this.directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
    }

    internal static byte[]? ReadImport(string path)
    {
        path = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() && (path.StartsWith(@"\\") || path.AsSpan(2).Contains(':')))
            throw new InvalidDataException();
        using var paths = new Paths();
        var parent = paths.Hold(Path.GetDirectoryName(path)!);
        return Read(parent, path, MaxBytes);
    }

    private static byte[]? Read(SafeFileHandle parent, string path, int limit)
    {
        // Reuse the scanner's no-follow opens and regular-file checks, including
        // non-blocking opens on Linux so an import cannot hang on a named pipe.
        using var input = Native.Read(parent, path);
        long length = input.Length;
        if (length > limit) return null;
        var bytes = new byte[length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException();
        return bytes;
    }

    private static byte[]? ReadCurrent(SafeFileHandle parent, string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        // A protected Windows file includes a small DPAPI envelope.
        return Read(parent, path, MaxBytes + 65536) ?? throw new InvalidDataException();
    }

    internal byte[]? Load()
    {
        if (!Directory.Exists(directory)) return null;
        using var paths = new Paths();
        var parent = paths.Hold(directory);
        byte[]? stored = ReadCurrent(parent, FilePath);
        if (stored == null) return null;
        original = SHA256.HashData(stored);
        byte[] data = Protect ? WindowsData(stored, protect: false) : stored;
        if (data.Length > MaxBytes) throw new InvalidDataException();
        return data;
    }

    private bool Matches(byte[]? data) => data == null ? original == null :
        original != null && SHA256.HashData(data).SequenceEqual(original);

    private bool IsCurrent()
    {
        if (!Directory.Exists(directory)) return original == null;
        using var paths = new Paths();
        return Matches(ReadCurrent(paths.Hold(directory), FilePath));
    }

    internal bool TrySave(byte[] data, ThemeProfile? checkOwner = null)
    {
        if (data.Length > MaxBytes) throw new InvalidDataException("The file exceeds 16 MiB.");
        // Serialize writers across app instances, then compare the complete
        // previous file. This also detects changes that retain a revision ID.
        using var gate = new Mutex(false, "JAMDupDetectorAppearance",
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(1))) throw new IOException();
        }
        catch (AbandonedMutexException) { /* We own the lock. Re-check the file as usual. */ }
        try
        {
            using var paths = new Paths();
            var parent = paths.Hold(directory, create: original == null);
            // Anchor Linux writes to the open directory as well as validating
            // that the original path still identifies that same directory.
            string target = OperatingSystem.IsLinux()
                ? $"/proc/self/fd/{parent.DangerousGetHandle()}" : directory;
            string path = Path.Combine(target, fileName);
            byte[] stored = Protect ? WindowsData(data, protect: true) : data;
            var next = SHA256.HashData(stored);
            string temp = Path.Combine(target, $"{Guid.NewGuid():N}.tmp");
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            bool created = false;
            try
            {
                using (var file = new FileStream(temp, options))
                {
                    created = true;
                    file.Write(stored);
                    file.Flush(flushToDisk: true);
                }
                paths.Validate();
                byte[]? current = ReadCurrent(parent, path);
                // A personal override added by a second window can change who
                // owns a visible default. Check both snapshots under the same lock.
                if (!Matches(current) || checkOwner?.IsCurrent() == false) return false;
                if (current != null && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
                    throw new UnauthorizedAccessException("This file is read-only.");
                if (OperatingSystem.IsLinux() && current != null && fileName is not (Preference or Personal))
                {
                    // A portable installation may be shared. Keep the original
                    // read/write permissions on its catalog when replacing it.
                    var mode = File.GetUnixFileMode(path);
                    if ((mode & UnixFileMode.UserWrite) == 0)
                        throw new UnauthorizedAccessException("This file is read-only.");
                    File.SetUnixFileMode(temp, mode & (UnixFileMode)0x1ff);
                }
                File.Move(temp, path, overwrite: original != null);
                created = false;
                original = next;
                return true;
            }
            finally
            {
                if (created) File.Delete(temp);
                GC.KeepAlive(parent);
            }
        }
        finally { gate.ReleaseMutex(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        internal int Size;
        internal nint Data;
    }

    // Current Windows user only. Do not prompt or use machine-wide scope.
    private static byte[] WindowsData(byte[] input, bool protect)
    {
        const int noUi = 1;
        var pinned = GCHandle.Alloc(input, GCHandleType.Pinned);
        Blob result = default;
        try
        {
            var source = new Blob { Size = input.Length, Data = pinned.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref source, 0, 0, 0, 0, noUi, out result)
                : CryptUnprotectData(ref source, 0, 0, 0, 0, noUi, out result);
            if (!ok || result.Size <= 0 || result.Size > MaxBytes + 65536)
                throw new CryptographicException();
            var data = new byte[result.Size];
            Marshal.Copy(result.Data, data, 0, data.Length);
            return data;
        }
        finally
        {
            if (result.Data != 0) LocalFree(result.Data);
            pinned.Free();
        }
    }

    [DllImport("crypt32.dll")]
    private static extern bool CryptProtectData(ref Blob data, nint description, nint entropy,
        nint reserved, nint prompt, int flags, out Blob protectedData);
    [DllImport("crypt32.dll")]
    private static extern bool CryptUnprotectData(ref Blob data, nint description, nint entropy,
        nint reserved, nint prompt, int flags, out Blob plainData);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint buffer);
}
