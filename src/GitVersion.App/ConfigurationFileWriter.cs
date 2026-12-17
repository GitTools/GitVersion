using System.Runtime.Versioning;
using System.Security.AccessControl;

namespace GitVersion;

internal static class ConfigurationFileWriter
{
    internal static void Replace(string path, byte[] original, Action<Stream> write)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        var staged = CreateStagedFile(path, original, temporary);
        try
        {
            using (staged)
            {
                write(staged);
                staged.Flush(flushToDisk: true);

                // Reopen by name to detect a replacement while the candidate was staged.
                using var current = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                VerifyUnchanged(current, original);
                if (OperatingSystem.IsWindows())
                {
                    WindowsFileRename.Replace(staged.SafeFileHandle, path);
                    return;
                }
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static FileStream CreateStagedFile(string path, byte[] original, string temporary)
    {
        using var source = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
        VerifyUnchanged(source, original);
        if (OperatingSystem.IsWindows())
        {
            return CreateWindowsFile(path, temporary);
        }

        var staged = new FileStream(temporary, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        try
        {
            UnixFilePermissions.Copy(source.SafeFileHandle, staged.SafeFileHandle);
            return staged;
        }
        catch
        {
            staged.Dispose();
            File.Delete(temporary);
            throw;
        }
    }

    private static void VerifyUnchanged(Stream stream, byte[] original)
    {
        if (stream.Length == original.Length)
        {
            var current = new byte[original.Length];
            stream.ReadExactly(current);
            if (current.AsSpan().SequenceEqual(original))
            {
                return;
            }
        }
        throw new WarningException("The configuration changed during editing. Reopen it before saving.");
    }

    [SupportedOSPlatform("windows")]
    private static FileStream CreateWindowsFile(string path, string temporary)
    {
        const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access;
        var security = new FileInfo(path).GetAccessControl(sections);
        const FileSystemRights rights = FileSystemRights.Write | FileSystemRights.ReadPermissions | FileSystemRights.Delete;
        var access = security.AreAccessRulesProtected ? rights | FileSystemRights.ChangePermissions : rights;
        var stream = new FileInfo(temporary).Create(FileMode.CreateNew, access, FileShare.None, 4096, FileOptions.None, security);
        try
        {
            // Creation can apply directory inheritance. Explicitly persist a protected
            // DACL on the empty file before verifying the complete descriptor.
            if (security.AreAccessRulesProtected)
            {
                var rules = new FileSecurity();
                rules.SetSecurityDescriptorBinaryForm(security.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
                stream.SetAccessControl(rules);
            }

            if (stream.GetAccessControl().GetSecurityDescriptorSddlForm(sections) != security.GetSecurityDescriptorSddlForm(sections))
            {
                throw new IOException("Cannot preserve configuration ownership and permissions.");
            }
            return stream;
        }
        catch
        {
            stream.Dispose();
            File.Delete(temporary);
            throw;
        }
    }
}
