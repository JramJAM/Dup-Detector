using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DupDetector.Core;

internal static partial class Native
{
    private static Statx LinuxInfo(SafeFileHandle handle)
    {
        if (statx(Fd(handle), "", 0x1000, 0x7ff, out var info) != 0) throw Error("file status");
        return info;
    }

    internal static FileId DirectoryId(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            var i = Info(handle);
            return new(i.Volume, ((ulong)i.IndexHigh << 32) | i.IndexLow);
        }
        var s = LinuxInfo(handle);
        if ((s.Mask & 0x101) != 0x101 || (s.Mode & 0xf000) != 0x4000)
            throw new IOException("Unable to verify directory identity.");
        return new(((ulong)s.DeviceMajor << 32) | s.DeviceMinor, s.Inode);
    }

    // Windows read handles exclude writers. Linux advisory locks cannot force
    // other software to cooperate, so also detect writes that reset mtime.
    internal static (long, uint) ChangeStamp(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows()) return default;
        var s = LinuxInfo(handle);
        if ((s.Mask & 0x80) == 0) throw new IOException("Unable to verify file change time.");
        return (s.ChangeSeconds, s.ChangeNanoseconds);
    }

    internal static void Delete(FileStream file, SafeFileHandle source, string path, FileId id,
        Action verify, List<string> warnings)
    {
        if (Identity(file.SafeFileHandle) != id) throw new IOException("File changed.");
        if (OperatingSystem.IsWindows())
        {
            // FileDispositionInfo applies to the open, verified file, even if
            // the name gets reused after the handle closes. Never delete by path.
            int delete = 1;
            if (!SetDisposition(file.SafeFileHandle, 4, ref delete, sizeof(int))) throw Error(path);
            return;
        }

        // Linux has no unlink-by-handle. First atomically take the entry into a
        // new owner-only directory on the same volume, then check it again.
        // No successful rename is followed by an unchecked unlink.
        string name = Path.GetFileName(path);
        string staging = Paths.PendingPrefix + Guid.NewGuid().ToString("N");
        string pending = Path.Combine(Path.GetDirectoryName(path)!, staging);
        int parent = Fd(source);
        if (mkdirat(parent, staging, 0x1c0) != 0) throw Error(pending);
        try
        {
            using var isolated = DirectoryHandle(pending, source, false);
            var dir = LinuxInfo(isolated);
            if ((dir.Mask & 0xa) != 0xa || dir.Owner != geteuid() || (dir.Mode & 0x3f) != 0)
                throw new IOException("Private deletion staging is unavailable on this file system.");

            int temp = Fd(isolated);
            CheckPath(source, path, id);
            if (renameat2(parent, name, temp, name, 1) != 0) throw Error(path);
            try
            {
                CheckPath(isolated, path, id);
                verify();
                CheckPath(isolated, path, id);
                if (unlinkat(temp, name, 0) != 0) throw Error(path);
            }
            catch (Exception error)
            {
                // Cancellation or a changed file must leave the entry intact.
                // Never overwrite a new arrival at its original location.
                if (renameat2(temp, name, parent, name, 1) != 0)
                    throw new IOException($"Could not return the staged file. Check {Path.Combine(pending, name)}", error);
                throw;
            }
            finally { GC.KeepAlive(isolated); }
        }
        finally
        {
            if (unlinkat(parent, staging, 0x200) != 0) // AT_REMOVEDIR, empty directories only
                warnings.Add($"Could not remove the temporary folder ({pending}).");
            GC.KeepAlive(source);
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    private static extern bool SetDisposition(SafeFileHandle file, int kind, ref int delete, int length);
    [DllImport("libc", SetLastError = true)]
    private static extern uint geteuid();
    [DllImport("libc", SetLastError = true)]
    private static extern int unlinkat(int directory, string name, int flags);
}
