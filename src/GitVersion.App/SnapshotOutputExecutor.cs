using System.IO.Abstractions;
using GitVersion.Configuration;
using GitVersion.OutputVariables;

namespace GitVersion;

internal sealed class SnapshotOutputExecutor(IFileSystem fileSystem, ConfigurationResolver resolver, IGitVersionOutputTool output)
{
    private static readonly UTF8Encoding SnapshotEncoding = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    public void Execute(GitVersionOptions options)
    {
        var variables = VersionVariableSerializer.FromSnapshot(ReadSnapshot(options.InputFile));
        var updateBuildNumber = ResolveBuildNumber(options);

        output.OutputVariables(variables, updateBuildNumber);
        output.UpdateAssemblyInfo(variables);
        output.UpdateWixVersionFile(variables);
    }

    private string ReadSnapshot(string? inputFile)
    {
        using var stream = inputFile is null or "-"
            ? OpenStandardInput(Console.IsInputRedirected)
            : fileSystem.File.OpenRead(inputFile);
        // Consume an optional UTF-8 preamble without switching to a permissive decoder.
        using var reader = new StreamReader(stream, SnapshotEncoding, detectEncodingFromByteOrderMarks: false);
        try
        {
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            throw new WarningException("Expected a UTF-8 encoded variables JSON document.");
        }
    }

    internal static Stream OpenStandardInput(bool redirected) => redirected
        ? Console.OpenStandardInput()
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
