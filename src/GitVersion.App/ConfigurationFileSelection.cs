using System.IO.Abstractions;
using GitVersion.Configuration;
using GitVersion.Extensions;

namespace GitVersion;

internal static class ConfigurationFileSelection
{
    internal static string? SelectFile(this IConfigurationFileLocator locator, IFileSystem fileSystem, string directory, string? config)
    {
        if (config is { } explicitFile)
        {
            return fileSystem.Path.GetFullPath(explicitFile, directory);
        }

        var root = fileSystem.FindGitDir(directory)?.WorkingTreeDirectory;
        if (root is not null)
        {
            locator.Verify(directory, root);
        }
        return locator.GetConfigurationFile(directory) ?? locator.GetConfigurationFile(root);
    }
}
