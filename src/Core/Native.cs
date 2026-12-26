using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DupDetector.Core;

internal readonly record struct FileId(ulong Volume, ulong Number);

// Do not fall back to a copy followed by a delete on a volume boundary.
// On Windows rename the actual file opened for comparison. On Linux rename
// relative to verified directory descriptors, never replacing a destination.
internal static partial class Native
{
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint DeleteAccess = 0x10000;

    internal static SafeFileHandle DirectoryHandle(string path, SafeFileHandle? parent, bool create)
    {
        if (OperatingSystem.IsWindows())
        {
            if (create && !Directory.Exists(path)) Directory.CreateDirectory(path);
            var h = CreateFileW(LongPath(path), 0x81, FileShare.ReadWrite, 0, 3,
                OpenReparsePoint | BackupSemantics, 0);
            if (h.IsInvalid) throw Error(path);
            try
            {
                var flags = Info(h).Attributes;
                if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException($"Linked or invalid directory skipped ({path})");
                return h;
            }
            catch { h.Dispose(); throw; }
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        string name = parent == null ? path : Path.GetFileName(path);
        int fd = parent == null ? -100 : Fd(parent);
        if (create && parent != null && mkdirat(fd, name, 0x1c0) != 0 && Marshal.GetLastPInvokeError() != 17)
            throw Error(path); // mkdir 0700, EEXIST is acceptable only if opened as an unlinked directory below
        return OpenLinux(fd, name, 0x200000 | 0x20000 | 0x10000); // O_PATH | O_NOFOLLOW | O_DIRECTORY
    }

    internal static FileStream Read(SafeFileHandle directory, string path, bool forRename = false)
    {
        SafeFileHandle h;
        if (OperatingSystem.IsWindows())
        {
            h = CreateFileW(LongPath(path), 0x80000000 | (forRename ? DeleteAccess : 0u),
                FileShare.Read, 0, 3, OpenReparsePoint | 0x08000000, 0);
            if (h.IsInvalid) throw Error(path);
        }
        else
        {
            h = OpenLinux(Fd(directory), Path.GetFileName(path), 0x20000 | 0x800); // O_NOFOLLOW | O_NONBLOCK
        }
        try
        {
            Identity(h);
            // Coordinate independent app instances even for opposite keep rules.
            if (OperatingSystem.IsLinux() && flock(Fd(h), (forRename ? 2 : 1) | 4) != 0)
                throw Error(path); // LOCK_EX or LOCK_SH, always LOCK_NB
            // Every verification pass must read fresh bytes, including small files.
            return new FileStream(h, FileAccess.Read, 1);
        }
        catch { h.Dispose(); throw; }
    }

    internal static FileId Identity(SafeFileHandle h)
    {
        if (OperatingSystem.IsWindows())
        {
            var i = Info(h);
            if (i.Links != 1 || (i.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new IOException("Linked or non-regular file skipped.");
            return new(i.Volume, ((ulong)i.IndexHigh << 32) | i.IndexLow);
        }
        return LinuxIdentity(Fd(h), "", 0x1000); // AT_EMPTY_PATH
    }

    private static FileId LinuxIdentity(int fd, string name, int flags)
    {
        if (statx(fd, name, flags, 0x7ff, out var s) != 0) throw Error(name);
        if ((s.Mask & 0x105) != 0x105 || s.Links != 1 || (s.Mode & 0xf000) != 0x8000)
            throw new IOException("Linked or non-regular file skipped.");
        return new(((ulong)s.DeviceMajor << 32) | s.DeviceMinor, s.Inode);
    }

    internal static void CheckPath(SafeFileHandle directory, string path, FileId id)
    {
        if (OperatingSystem.IsLinux() && LinuxIdentity(Fd(directory), Path.GetFileName(path), 0x100) != id)
            throw new IOException($"File replaced ({path})");
    }

    internal static void Rename(FileStream file, SafeFileHandle source, SafeFileHandle destination,
        string path, string output, FileId id)
    {
        if (Identity(file.SafeFileHandle) != id) throw new IOException("File changed.");
        if (OperatingSystem.IsWindows())
        {
            // FILE_RENAME_INFO, with ReplaceIfExists = FALSE and RootDirectory = NULL.
            byte[] name = System.Text.Encoding.Unicode.GetBytes(LongPath(output));
            int lengthOffset = 2 * IntPtr.Size;
            int size = lengthOffset + 4 + name.Length + 2;
            nint data = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.WriteIntPtr(data, 0);
                Marshal.WriteIntPtr(data, IntPtr.Size, 0);
                Marshal.WriteInt32(data, lengthOffset, name.Length);
                Marshal.Copy(name, 0, data + lengthOffset + 4, name.Length);
                Marshal.WriteInt16(data, size - 2, 0);
                if (!SetFileInformationByHandle(file.SafeFileHandle, 3, data, size)) throw Error(output);
            }
            finally { Marshal.FreeHGlobal(data); }
        }
        else
        {
            CheckPath(source, path, id);
            if (renameat2(Fd(source), Path.GetFileName(path), Fd(destination), Path.GetFileName(output), 1) != 0)
                throw Error(output);
        }
    }

    private static string LongPath(string path) =>
        path.StartsWith(@"\\") ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    internal static string ResolvedPath(SafeFileHandle handle)
    {
        var buffer = new System.Text.StringBuilder(512);
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity)
        {
            buffer.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }
        if (length == 0 || length >= buffer.Capacity) throw Error("chosen folder");
        return buffer.ToString();
    }

    private static IOException Error(string path) =>
        new($"{new Win32Exception(Marshal.GetLastPInvokeError()).Message} ({path})");

    private static WinInfo Info(SafeFileHandle handle) =>
        GetFileInformationByHandle(handle, out var info) ? info : throw Error("file information");

    private static int Fd(SafeFileHandle h) => h.DangerousGetHandle().ToInt32();

    private static SafeFileHandle OpenLinux(int directory, string path, int flags)
    {
        int fd = openat(directory, path, flags | 0x80000); // O_CLOEXEC
        return fd < 0 ? throw Error(path) : new SafeFileHandle(fd, true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinInfo
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(96)] public long ChangeSeconds;
        [FieldOffset(104)] public uint ChangeNanoseconds;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, nint security,
        uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out WinInfo info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, System.Text.StringBuilder path,
        uint capacity, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, nint buffer, int length);

    [DllImport("libc", SetLastError = true)]
    private static extern int openat(int directory, string path, int flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int mkdirat(int directory, string path, uint mode);
    [DllImport("libc", SetLastError = true)]
    private static extern int flock(int file, int operation);
    [DllImport("libc", SetLastError = true)]
    private static extern int statx(int fd, string name, int flags, uint mask, out Statx info);
    [DllImport("libc", SetLastError = true)]
    private static extern int renameat2(int oldFd, string oldName, int newFd, string newName, uint flags);
}
