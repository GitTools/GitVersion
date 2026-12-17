using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GitVersion;

[SupportedOSPlatform("windows")]
internal static partial class WindowsFileRename
{
    // File.Move cannot replace a destination held by an existing Windows reader.
    // FileRenameInfoEx with POSIX semantics keeps that reader on the old file.
    internal static void Replace(SafeFileHandle staged, string path)
    {
        const int fileRenameInfoEx = 22;
        const int replaceIfExists = 1;
        const int posixSemantics = 2;

        // FILE_RENAME_INFO has a DWORD flags field, an aligned (null) root
        // directory handle, a DWORD byte count and the UTF-16 destination.
        var lengthOffset = 2 * IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(int);
        var destination = Path.GetFullPath(path);
        var nameLength = Encoding.Unicode.GetByteCount(destination);
        var info = new byte[nameOffset + nameLength + sizeof(char)];
        BitConverter.TryWriteBytes(info.AsSpan(), replaceIfExists | posixSemantics);
        BitConverter.TryWriteBytes(info.AsSpan(lengthOffset), nameLength);
        Encoding.Unicode.GetBytes(destination, info.AsSpan(nameOffset));

        if (SetFileInformationByHandle(staged, fileRenameInfoEx, info, info.Length) == 0)
        {
            var error = new Win32Exception(Marshal.GetLastPInvokeError());
            throw new IOException($"Cannot atomically replace the configuration file ({error.NativeErrorCode}). {error.Message}", error);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int SetFileInformationByHandle(SafeFileHandle file, int infoClass, byte[] info, int size);
}
