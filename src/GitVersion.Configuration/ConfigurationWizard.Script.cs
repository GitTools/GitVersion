using System.Globalization;
using SharpYaml;

namespace GitVersion.Configuration;

internal sealed partial class ConfigurationWizard
{
    internal static string Script(string? original, string? workflow, string[] assignments, string[] removals, ConfigurationResolver resolver)
    {
        var silent = new WizardPrompts((_, _) => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), _ => { });
        var draft = original == null
            ? new ConfigurationWizard(workflow ?? throw new WarningException("Specify --workflow for scripted initialization."), resolver, silent)
            : new ConfigurationWizard(original, silent, resolver);
        if (original != null && workflow != null)
        {
            draft.SelectWorkflow(workflow);
        }
        foreach (var removal in removals)
        {
            var path = ParsePath(removal);
            if (draft.changes.RemoveAll(item => item.Path.SequenceEqual(path)) == 0)
            {
                throw new WarningException($"No explicit override at '{removal}'.");
            }
        }
        foreach (var assignment in assignments)
        {
            draft.ApplyAssignment(assignment);
        }
        return draft.GenerateCandidate();
    }

    private void ApplyAssignment(string assignment)
    {
        var parts = assignment.Split('=', 2);
        if (parts.Length != 2)
        {
            throw new WarningException("Use --set path=value.");
        }
        var path = ParsePath(parts[0]);
        var type = WizardField.At(path).Type;
        object? value;
        try
        {
            value = ParseValue(Nullable.GetUnderlyingType(type) ?? type, parts[1]);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or YamlException or ArgumentException)
        {
            throw new WarningException($"Invalid value for --set '{parts[0]}'. {ex.Message}");
        }
        if (value == null && (type != typeof(string) && Nullable.GetUnderlyingType(type) == null || path[1] == "merge-message-formats"))
        {
            throw new WarningException($"The setting '{parts[0]}' does not support null.");
        }
        Set(path, value);
    }

    // A literal dot in a branch or merge format name is escaped as \.
    private static string[] SplitPath(string name)
    {
        var segments = new List<string>();
        var start = 0;
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] == '.' && (i == 0 || name[i - 1] != '\\'))
            {
                segments.Add(name[start..i].Replace(@"\.", ".", StringComparison.Ordinal));
                start = i + 1;
            }
        }
        segments.Add(name[start..].Replace(@"\.", ".", StringComparison.Ordinal));
        return [.. segments];
    }

    private static string[] ParsePath(string name)
    {
        var path = SplitPath(name);
        if (path.Length >= 2 && path.All(part => !string.IsNullOrWhiteSpace(part)))
        {
            try
            {
                var field = WizardField.At(path);
                if (!field.IsMap && !field.IsGroup)
                {
                    return path;
                }
            }
            catch (InvalidOperationException)
            {
                // A missing model property is an invalid public path.
            }
        }
        throw new WarningException($"Unknown or incomplete v7 setting '{name}'. Use a calculation or output property path.");
    }

    private object? ParseValue(Type type, string input)
    {
        if (input == "null")
        {
            return null;
        }
        if (type.IsArray || type == typeof(HashSet<string>))
        {
            return ParseList(input);
        }
        if (type == typeof(int))
        {
            return int.Parse(input, CultureInfo.InvariantCulture);
        }
        if (type == typeof(bool))
        {
            return bool.Parse(input);
        }
        if (input is ['"', .., '"'] or ['\'', .., '\''])
        {
            return this.serializer.Deserialize<string>(input);
        }
        return input;
    }

    private void SwitchWorkflow()
    {
        var selected = this.ui.Ask("Switch workflow and keep explicit overrides", [.. ConfigurationStarter.Workflows, "Back"]);
        if (selected != "Back")
        {
            SelectWorkflow(selected);
        }
    }

    private void SelectWorkflow(string selected)
    {
        this.inherited = ConfigurationStarter.Build(selected);
        this.workflow = selected;
        if (this.original != null)
        {
            Set(["workflow"], selected);
        }
    }
}
