using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace GitVersion;

[UnsupportedOSPlatform("windows")]
internal static partial class UnixFilePermissions
{
    internal static void Copy(SafeFileHandle source, SafeFileHandle destination)
    {
        var owner = GetOwner(source);
        if (GetOwner(destination) != owner)
        {
            Check(ChangeOwner(destination, owner.User, owner.Group));
        }

        // A newly created sibling can inherit an ACL that the original never had.
        // Replace or remove it before restoring the mode, which includes the ACL mask.
        if (OperatingSystem.IsMacOS())
        {
            CopyMacAcl(source, destination);
        }
        else
        {
            CopyLinuxAcl(source, destination);
        }
        var mode = File.GetUnixFileMode(source);
        File.SetUnixFileMode(destination, mode);
        if (File.GetUnixFileMode(destination) != mode || GetOwner(destination) != owner)
        {
            throw new IOException("Cannot preserve configuration ownership and permissions.");
        }
    }

    internal static (uint User, uint Group) GetOwner(SafeFileHandle file)
    {
        if (OperatingSystem.IsMacOS())
        {
            MacStat stat;
            Check(RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? MacStat64(file, out stat)
                : MacStatArm(file, out stat));
            return (stat.User, stat.Group);
        }
        if (OperatingSystem.IsLinux())
        {
            const int emptyPath = 0x1000;
            const uint uidAndGid = 0x18;
            Check(Statx(file, "", emptyPath, uidAndGid, out var stat));
            if ((stat.Mask & uidAndGid) == uidAndGid)
            {
                return (stat.User, stat.Group);
            }
        }
        throw new PlatformNotSupportedException("Cannot determine configuration ownership on this platform.");
    }

    private static void CopyMacAcl(SafeFileHandle source, SafeFileHandle destination)
    {
        const int extended = 0x100;
        const int noEntry = 2;
        var acl = GetAcl(source, extended);
        if (acl == 0 && Marshal.GetLastPInvokeError() == noEntry)
        {
            acl = EmptyAcl(0);
        }
        if (acl == 0)
        {
            throw NativeError();
        }
        try
        {
            Check(SetAcl(destination, acl, extended));
        }
        finally
        {
            FreeAcl(acl);
        }
    }

    private static void CopyLinuxAcl(SafeFileHandle source, SafeFileHandle destination)
    {
        const string name = "system.posix_acl_access";
        const int noData = 61;
        const int notSupported = 95;
        // Linux limits extended attribute values to 64 KiB.
        var buffer = new byte[65536];
        var length = GetAttribute(source, name, buffer, (nuint)buffer.Length);
        if (length >= 0)
        {
            Check(SetAttribute(destination, name, buffer, (nuint)length, 0));
        }
        else if (Marshal.GetLastPInvokeError() is noData or notSupported)
        {
            if (RemoveAttribute(destination, name) < 0 && Marshal.GetLastPInvokeError() is not (noData or notSupported))
            {
                throw NativeError();
            }
        }
        else
        {
            throw NativeError();
        }
    }

    private static void Check(int result)
    {
        if (result < 0)
        {
            throw NativeError();
        }
    }

    private static IOException NativeError() =>
        new("Cannot preserve configuration ownership and permissions.", new Win32Exception(Marshal.GetLastPInvokeError()));

    // Darwin's 64-bit struct stat and Linux's fixed-size statx ABI.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct MacStat
    {
        [FieldOffset(16)] internal uint User;
        [FieldOffset(20)] internal uint Group;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStatx
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(20)] internal uint User;
        [FieldOffset(24)] internal uint Group;
    }

    [LibraryImport("libc", EntryPoint = "fchown", SetLastError = true)]
    private static partial int ChangeOwner(SafeFileHandle file, uint user, uint group);

    [LibraryImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static partial int MacStat64(SafeFileHandle file, out MacStat stat);

    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int MacStatArm(SafeFileHandle file, out MacStat stat);

    [LibraryImport("libc", EntryPoint = "acl_get_fd_np", SetLastError = true)]
    private static partial nint GetAcl(SafeFileHandle file, int type);

    [LibraryImport("libc", EntryPoint = "acl_init", SetLastError = true)]
    private static partial nint EmptyAcl(int count);

    [LibraryImport("libc", EntryPoint = "acl_set_fd_np", SetLastError = true)]
    private static partial int SetAcl(SafeFileHandle file, nint acl, int type);

    [LibraryImport("libc", EntryPoint = "acl_free")]
    private static partial int FreeAcl(nint acl);

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(SafeFileHandle file, string path, int flags, uint mask, out LinuxStatx stat);

    [LibraryImport("libc", EntryPoint = "fgetxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetAttribute(SafeFileHandle file, string name, [Out] byte[] value, nuint size);

    [LibraryImport("libc", EntryPoint = "fsetxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetAttribute(SafeFileHandle file, string name, byte[] value, nuint size, int flags);

    [LibraryImport("libc", EntryPoint = "fremovexattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RemoveAttribute(SafeFileHandle file, string name);
}
