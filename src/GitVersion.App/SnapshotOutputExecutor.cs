using System.IO.Abstractions;
using GitVersion.Configuration;
using GitVersion.OutputVariables;

namespace GitVersion;

internal sealed class SnapshotOutputExecutor(IFileSystem fileSystem, ConfigurationResolver resolver, IGitVersionOutputTool output)
{
    public void Execute(GitVersionOptions options)
    {
        var json = options.InputFile is null or "-"
            ? ReadInput(Console.IsInputRedirected, Console.In)
            : fileSystem.File.ReadAllText(options.InputFile);
        var variables = VersionVariableSerializer.FromSnapshot(json);
        var updateBuildNumber = ResolveBuildNumber(options);

        output.OutputVariables(variables, updateBuildNumber);
        output.UpdateAssemblyInfo(variables);
        output.UpdateWixVersionFile(variables);
    }

    internal static string ReadInput(bool redirected, TextReader reader) => redirected
        ? reader.ReadToEnd()
        : throw new WarningException("Pipe 'gitversion calculate' into 'gitversion output' or specify --input <file>.");

    private bool ResolveBuildNumber(GitVersionOptions options)
    {
        var info = options.ConfigurationInfo;
        if (!options.Output.Contains(OutputType.BuildServer) && info.ConfigurationFile == null && info.OverrideConfiguration?.Count is not > 0)
        {
            return false;
        }

        var file = info.ConfigurationFile ?? DiscoverConfiguration(options.WorkingDirectory);
        var content = file == null ? null : fileSystem.File.ReadAllText(file);
        return resolver.Resolve(content, info.OverrideConfiguration).UpdateBuildNumber;
    }

    private string? DiscoverConfiguration(string directory)
    {
        var files = fileSystem.Directory.EnumerateFiles(directory)
            .Where(file => ConfigurationFileLocator.SupportedConfigFileNames.Contains(fileSystem.Path.GetFileName(file), StringComparer.OrdinalIgnoreCase))
            .Take(2).ToArray();
        return files.Length > 1
            ? throw new WarningException("Ambiguous configuration file selection. Specify a file with --config.")
            : files.SingleOrDefault();
    }
}
