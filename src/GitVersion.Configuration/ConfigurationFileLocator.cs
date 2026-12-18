using System.IO.Abstractions;
using GitVersion.Extensions;
using GitVersion.Helpers;

namespace GitVersion.Configuration;

internal class ConfigurationFileLocator(
    IFileSystem fileSystem,
    ILogger<ConfigurationFileLocator> logger,
    IOptions<GitVersionOptions> options)
    : IConfigurationFileLocator
{
    public const string DefaultFileName = "GitVersion.yml";
    public const string DefaultAlternativeFileName = "GitVersion.yaml";
    public const string DefaultFileNameDotted = $".{DefaultFileName}";
    public const string DefaultAlternativeFileNameDotted = $".{DefaultAlternativeFileName}";

    private static readonly string[] SupportedConfigFileNames =
    [
        DefaultFileName,
        DefaultAlternativeFileName,
        DefaultFileNameDotted,
        DefaultAlternativeFileNameDotted
    ];

    internal static bool IsSupportedFileName(string? name) =>
        SupportedConfigFileNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    private readonly IFileSystem fileSystem = fileSystem.NotNull();
    private readonly ILogger<ConfigurationFileLocator> logger = logger.NotNull();
    private readonly IOptions<GitVersionOptions> options = options.NotNull();

    private string? ConfigurationFile => this.options.Value.ConfigurationInfo.ConfigurationFile;

    public void Verify(string? workingDirectory, string? projectRootDirectory)
    {
        if (FileSystemHelper.Path.IsPathRooted(ConfigurationFile))
        {
            return;
        }

        if (FileSystemHelper.Path.Equal(workingDirectory, projectRootDirectory))
        {
            return;
        }

        WarnAboutAmbiguousConfigFileSelection(workingDirectory, projectRootDirectory);
    }

    public string? GetConfigurationFile(string? directoryPath)
    {
        var customConfigurationFile = GetCustomConfigurationFilePathIfEligable(directoryPath);
        if (!string.IsNullOrWhiteSpace(customConfigurationFile))
        {
            this.logger.LogInformation("Found configuration file at '{CustomConfigurationFile}'", customConfigurationFile);
            return customConfigurationFile;
        }

        if (string.IsNullOrWhiteSpace(directoryPath) || !this.fileSystem.Directory.Exists(directoryPath))
        {
            return null;
        }

        var files = this.fileSystem.Directory.GetFiles(directoryPath);
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var fileName in SupportedConfigFileNames)
        {
            this.logger.LogDebug("Trying to find configuration file {FileName} at '{DirectoryPath}'", fileName, directoryPath);
            var matchingFile = files.FirstOrDefault(file => string.Equals(FileSystemHelper.Path.GetFileName(file), fileName, StringComparison.OrdinalIgnoreCase));
            if (matchingFile == null)
            {
                continue;
            }

            this.logger.LogInformation("Found configuration file at '{MatchingFile}'", matchingFile);
            return matchingFile;
        }

        return null;
    }

    private string? GetCustomConfigurationFilePathIfEligable(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(ConfigurationFile))
        {
            return null;
        }

        var configurationFilePath = ConfigurationFile;
        if (!string.IsNullOrWhiteSpace(directoryPath))
        {
            configurationFilePath = FileSystemHelper.Path.Combine(directoryPath, ConfigurationFile);
        }

        return this.fileSystem.File.Exists(configurationFilePath) ? configurationFilePath : null;
    }

    private void WarnAboutAmbiguousConfigFileSelection(string? workingDirectory, string? projectRootDirectory)
    {
        var workingConfigFile = GetConfigurationFile(workingDirectory);
        var projectRootConfigFile = GetConfigurationFile(projectRootDirectory);

        var hasConfigInWorkingDirectory = workingConfigFile is not null;
        var hasConfigInProjectRootDirectory = projectRootConfigFile is not null;

        if (hasConfigInProjectRootDirectory && hasConfigInWorkingDirectory)
        {
            throw new WarningException($"Ambiguous configuration file selection from '{workingConfigFile}' and '{projectRootConfigFile}'");
        }

        if (hasConfigInProjectRootDirectory || hasConfigInWorkingDirectory || IsSupportedFileName(ConfigurationFile))
        {
            return;
        }

        workingConfigFile = FileSystemHelper.Path.Combine(workingDirectory, ConfigurationFile);
        projectRootConfigFile = FileSystemHelper.Path.Combine(projectRootDirectory, ConfigurationFile);
        throw new WarningException($"The configuration file was not found at '{workingConfigFile}' or '{projectRootConfigFile}'");
    }
}
