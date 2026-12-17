using System.IO.Abstractions;
using GitVersion.Configuration;
using GitVersion.Extensions;
using GitVersion.Helpers;
using Spectre.Console;

namespace GitVersion;

internal abstract record ConfigurationWizardRequest(string Directory);
internal sealed record ConfigurationInitRequest(string Directory, string? Workflow, string? Output, bool Force, string[] Assignments) : ConfigurationWizardRequest(Directory);
internal sealed record ConfigurationEditRequest(string Directory, string? Config, string? Workflow, string[] Assignments,
    string[] Removals, string? Output, bool InPlace) : ConfigurationWizardRequest(Directory)
{
    internal bool Scripted => Workflow != null || Assignments.Length > 0 || Removals.Length > 0;
}

internal sealed class ConfigurationWizardExecutor(
    Arguments arguments,
    IFileSystem fileSystem,
    IConsole console,
    IConfigurationFileLocator locator,
    ConfigurationResolver resolver)
{
    internal ConfigurationWizardRequest? Request => arguments.Wizard;

    internal int Execute(ConfigurationWizardRequest request)
    {
        var directory = Path.GetFullPath(request.Directory);
        if (!fileSystem.Directory.Exists(directory))
        {
            throw new WarningException("The selected directory does not exist.");
        }

        if (request is ConfigurationEditRequest edit)
        {
            return edit.Scripted
                ? EditFile(directory, edit.Config, (path, original) => new ConfigurationStarter.Candidate(
                    edit.InPlace ? path : edit.Output,
                    ConfigurationWizard.Script(original, edit.Workflow, edit.Assignments, edit.Removals, resolver), edit.InPlace))
                : RunEditor(InteractivePrompts("config edit requires an interactive terminal."), directory, edit.Config);
        }

        var init = (ConfigurationInitRequest)request;
        var output = init.Output is null ? null : Path.GetFullPath(init.Output, directory);
        if (init.Workflow is null)
        {
            return RunWizard(InteractivePrompts("A terminal is required. Try gitversion config init --workflow GitHubFlow/v1."), directory, output);
        }

        var yaml = ConfigurationWizard.Script(null, init.Workflow, init.Assignments, [], resolver);
        Write(output, yaml, init.Force);
        return 0;
    }

    private static WizardPrompts InteractivePrompts(string error)
    {
        var terminal = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
        if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected ||
            !terminal.Profile.Capabilities.Interactive || IsContinuousIntegration())
        {
            throw new WarningException(error);
        }
        return CreatePrompts(terminal);
    }

    internal int RunEditor(WizardPrompts prompts, string directory, string? config) =>
        EditFile(directory, config, (path, original) =>
            ConfigurationWizard.EditExisting(path, original, resolver, WithRepository(prompts, directory)));

    private static WizardPrompts WithRepository(WizardPrompts prompts, string directory)
    {
        var repository = new WizardRepository(directory);
        return prompts with { Calculate = repository.Calculate, Branches = repository.Branches };
    }

    private int EditFile(string directory, string? config, Func<string, string, ConfigurationStarter.Candidate?> edit)
    {
        var path = locator.SelectFile(fileSystem, directory, config);
        if (path is null || !fileSystem.File.Exists(path))
        {
            throw new WarningException("Configuration file not found. Specify an existing file with --config or use config init.");
        }

        // Bind the preview and save to the same target even if a link is redirected.
        path = fileSystem.File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        var bytes = fileSystem.File.ReadAllBytes(path);
        using var reader = new StreamReader(new MemoryStream(bytes));
        var original = reader.ReadToEnd();
        var candidate = edit(path, original);
        if (candidate == null)
        {
            return 1;
        }
        if (!candidate.Replace)
        {
            Write(candidate.Output == null ? null : Path.GetFullPath(candidate.Output, directory), candidate.Yaml, false);
        }
        else if (candidate.Yaml != original)
        {
            var encoding = reader.CurrentEncoding;
            ConfigurationFileWriter.Replace(path, bytes, stream =>
            {
                if (bytes.AsSpan().StartsWith(encoding.Preamble))
                {
                    stream.Write(encoding.Preamble);
                }
                stream.Write(encoding.GetBytes(candidate.Yaml));
            });
        }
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

        var result = ConfigurationStarter.RunWizard(resolver, destinations, WithRepository(prompts, directory));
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
            throw new WarningException($"The output file '{path}' already exists. Choose a different --output path.");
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
