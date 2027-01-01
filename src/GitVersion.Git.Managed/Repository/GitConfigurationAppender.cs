namespace GitVersion.Git;

/// <summary>Appends <c>[branch "name"]</c> sections to a git configuration file the way git itself writes it.</summary>
internal static class GitConfigurationAppender
{
    /// <summary>Like git, replace the file a symbolic link points at instead of the link.</summary>
    public static string ResolvePath(string path) => File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;

    /// <summary>Appends the sections to the <paramref name="original"/> content of the file and returns the new content.</summary>
    public static byte[] AppendBranches(string path, byte[] original, IEnumerable<(string Name, string Remote, string Merge)> branches)
    {
        // A line that ends with a backslash continues on the next one, so an empty line has to follow it.
        var endsWithBackslash = original.AsSpan().TrimEnd("\r\n"u8) is [.., (byte)'\\'];
        var content = new StringBuilder(endsWithBackslash ? "\n\n" : original is [.., not (byte)'\n'] ? "\n" : "");
        foreach (var (name, remote, merge) in branches)
        {
            content.Append($"[branch \"{Escape(name)}\"]\n\tremote = {FormatValue(remote)}\n\tmerge = {FormatValue(merge)}\n");
        }
        byte[] updated = [.. original, .. Encoding.UTF8.GetBytes(content.ToString())];
        Replace(path, original, updated);
        return updated;
    }

    /// <summary>
    /// Takes git's lock on the file and replaces its content, unless it is no longer the <paramref name="expected"/> one.
    /// A process that is killed while it holds the lock leaves it behind, so nothing slow may happen in between.
    /// </summary>
    public static void Replace(string path, byte[] expected, byte[] content)
    {
        var lockPath = path + ".lock";
        var lockFile = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (lockFile)
            {
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
                {
                    throw new IOException($"Another process changed '{path}'.");
                }

                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(lockPath, File.GetUnixFileMode(path));
                }

                lockFile.Write(content);
            }

            File.Move(lockPath, path, overwrite: true);
        }
        catch
        {
            File.Delete(lockPath);
            throw;
        }
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    // An unquoted '#' or ';' starts a comment.
    private static string FormatValue(string value) => value.AsSpan().ContainsAny('#', ';') ? $"\"{Escape(value)}\"" : Escape(value);
}
