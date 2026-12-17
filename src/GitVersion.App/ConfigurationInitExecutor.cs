using System.IO.Abstractions;
using GitVersion.Configuration;
using GitVersion.Extensions;
using GitVersion.Helpers;
using Spectre.Console;

namespace GitVersion;

internal sealed record ConfigurationInitRequest(string? Workflow, string? Output, bool Force, string Directory);

internal sealed class ConfigurationInitExecutor(
    Arguments arguments,
    IFileSystem fileSystem,
    IConsole console,
    IConfigurationFileLocator locator,
    ConfigurationResolver resolver)
{
    internal ConfigurationInitRequest? Request => arguments.Init;

    internal int Execute(ConfigurationInitRequest request)
    {
        var directory = Path.GetFullPath(request.Directory);
        if (!fileSystem.Directory.Exists(directory))
        {
            throw new WarningException("The selected directory does not exist.");
        }

        var output = request.Output is null ? null : Path.GetFullPath(request.Output, directory);
        if (request.Workflow is null)
        {
            var terminal = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
            if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected ||
                !terminal.Profile.Capabilities.Interactive || IsContinuousIntegration())
            {
                throw new WarningException("A terminal is required. Try gitversion config init --workflow GitHubFlow/v1.");
            }

            return RunWizard(CreatePrompts(terminal), directory, output);
        }

        var yaml = ConfigurationStarter.Generate(request.Workflow, resolver);
        Write(output, yaml, request.Force);
        return 0;
    }

    private static bool IsContinuousIntegration()
    {
        var ci = SysEnv.GetEnvironmentVariable("CI");
        return !string.IsNullOrWhiteSpace(ci) && ci != "0" && !string.Equals(ci, "false", StringComparison.OrdinalIgnoreCase);
    }

    internal int RunWizard(WizardPrompts prompts, string directory, string? output)
    {
        var file = output ?? Path.Combine(directory, ConfigurationFileLocator.DefaultFileName);
        var existing = output is null ? locator.GetConfigurationFile(directory) : null;
        existing ??= FindRootConflict(file);
        var destinations = new List<string>();
        if (existing is null && !fileSystem.File.Exists(file))
        {
            destinations.Add(file);
        }
        else
        {
            prompts.Show($"Configuration already exists at {existing ?? file}. Use --output with a custom name such as candidate.yml.");
        }
        if (output is null)
        {
            destinations.Add(ConfigurationStarter.Print);
        }
        if (destinations.Count == 0)
        {
            return 1;
        }

        var result = ConfigurationStarter.RunWizard(resolver, destinations, prompts);
        if (result is null)
        {
            return 1;
        }

        Write(result.Output, result.Yaml, false);
        return 0;
    }

    private static WizardPrompts CreatePrompts(IAnsiConsole terminal) =>
        new(
            (title, choices) => terminal.Prompt(new SelectionPrompt<string>().Title(Markup.Escape(title)).PageSize(12).WrapAround()
                .UseConverter(value => ConfigurationStarter.Presets.TryGetValue(value, out var preset)
                    ? $"{value} — {preset.Description}" : value switch
                    {
                        "Quick" => "Quick — use workflow defaults",
                        "Guided" => "Guided — customize common settings",
                        "Advanced" => "Advanced — explore all calculation and output settings",
                        "calculation.tag-prefix" => "Tag prefix pattern",
                        "calculation.next-version" => "Next version",
                        "calculation.mode" => "Default deployment mode",
                        "calculation.branches.main.increment" => "Version increment on main",
                        "calculation.branches.feature.label" => "Feature branch label",
                        "calculation.commit-message-incrementing" => "Version bumps from commit messages",
                        "output.update-build-number" => "Update the CI build number",
                        _ => Markup.Escape(value)
                    })
                .AddChoices(choices)),
            title => terminal.Prompt(new TextPrompt<string>(Markup.Escape(title)).AllowEmpty()),
            text => terminal.WriteLine(text));

    private string? FindRootConflict(string output)
    {
        if (!ConfigurationFileLocator.IsSupportedFileName(Path.GetFileName(output)))
        {
            return null;
        }

        // Discovery uses the output directory, which can differ from --target-path.
        var directory = Path.GetDirectoryName(output)!;
        var root = fileSystem.FindGitDir(directory)?.WorkingTreeDirectory;
        return root is null || FileSystemHelper.Path.Equal(directory, root)
            ? null : locator.GetConfigurationFile(root);
    }

    private void Write(string? output, string yaml, bool force)
    {
        if (output is null)
        {
            console.Write(yaml);
            return;
        }

        var path = output;
        if (!force && fileSystem.File.Exists(path))
        {
            throw new WarningException($"The output file '{path}' already exists. Use --force to replace it.");
        }

        // Recheck after the interactive preview and cover scripted writes too.
        if (FindRootConflict(path) is { } existing)
        {
            throw new WarningException($"Creating '{path}' would make configuration discovery ambiguous with '{existing}'. Use --output with a custom name such as candidate.yml.");
        }

        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            fileSystem.File.WriteAllText(temporary, yaml);
            fileSystem.File.Move(temporary, path, overwrite: force);
        }
        finally
        {
            if (fileSystem.File.Exists(temporary))
            {
                fileSystem.File.Delete(temporary);
            }
        }
    }
}
