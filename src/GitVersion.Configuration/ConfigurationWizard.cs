using System.Globalization;
using SharpYaml;

namespace GitVersion.Configuration;

internal sealed record WizardPrompts(Func<string, string[], string> Select, Func<string, string> Read, Action<string> Show)
{
    internal string Ask(string title, params string[] choices)
    {
        var answer = Select(title, [.. choices, "Cancel"]);
        return answer == "Cancel" ? throw new OperationCanceledException() : answer;
    }

    internal string? Input(string title)
    {
        var answer = Read($"{title} (:back or :cancel)");
        return answer switch
        {
            ":back" => null,
            ":cancel" => throw new OperationCanceledException(),
            _ => answer
        };
    }
}

internal sealed class ConfigurationWizard
{
    private static readonly string[] Guided =
    [
        "calculation.tag-prefix", "calculation.next-version", "calculation.mode",
        "calculation.branches.main.increment", "calculation.branches.feature.label",
        "calculation.commit-message-incrementing", "output.update-build-number"
    ];

    private readonly ConfigurationSerializer serializer = new();
    private readonly GitVersionConfiguration inherited;
    private readonly List<WizardOverride> changes = [];
    private readonly WizardPrompts ui;
    private readonly ConfigurationResolver resolver;
    private readonly string workflow;
    private readonly string starter;
    private readonly bool editing;

    internal ConfigurationWizard(string workflow, ConfigurationResolver resolver, WizardPrompts ui)
    {
        this.workflow = workflow;
        this.resolver = resolver;
        this.ui = ui;
        this.inherited = ConfigurationStarter.Build(workflow);
        this.starter = ConfigurationSerializer.SerializeOverrides(workflow, []);
        resolver.Resolve(this.starter);
    }

    // Load only values actually present in the file. The resolved model also
    // contains defaults and inferred branch relationships that must stay implicit.
    private ConfigurationWizard(Dictionary<object, object?> document, ConfigurationResolver resolver, WizardPrompts ui)
    {
        this.ui = ui;
        this.resolver = resolver;
        this.workflow = document.GetValueOrDefault("workflow") switch
        {
            "" => "No workflow",
            string name => name,
            _ => "GitFlow/v1 (default)"
        };
        var header = document.TryGetValue("workflow", out var explicitWorkflow)
            ? ConfigurationSerializer.SerializeOverrides([new WizardOverride(["workflow"], explicitWorkflow)])
            : null;
        this.inherited = (GitVersionConfiguration)resolver.Resolve(header);
        LoadOverrides(document, []);
        this.starter = ConfigurationSerializer.SerializeOverrides(this.changes);
        this.editing = true;
    }

    private void LoadOverrides(Dictionary<object, object?> document, string[] parent)
    {
        foreach (var (key, value) in document)
        {
            string[] path = [.. parent, (string)key];
            if (value is Dictionary<object, object?> { Count: > 0 } children)
            {
                LoadOverrides(children, path);
            }
            else
            {
                this.changes.Add(new(path, value));
            }
        }
    }

    internal static string? EditExisting(string path, string original, ConfigurationResolver resolver, WizardPrompts ui)
    {
        resolver.Resolve(original);
        var document = new ConfigurationSerializer().Deserialize<Dictionary<object, object?>>(original);
        var draft = new ConfigurationWizard(document, resolver, ui);
        try
        {
            while (true)
            {
                var mode = ui.Ask($"Edit {path} ({draft.workflow})", "Guided", "Advanced");
                while (draft.Edit(mode) is { } yaml)
                {
                    if (yaml == draft.starter)
                    {
                        ui.Show("No changes. The original file was left untouched.");
                        return original;
                    }
                    ui.Show($"Preview ({path})\n{yaml}");
                    if (ui.Ask("Replace this file? YAML formatting and comments will be lost.", "Back", "Save") == "Save")
                    {
                        return yaml;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    internal string? Edit(string mode)
    {
        this.ui.Show($"Inherited from {this.workflow}\n" + string.Join("\n", Guided.Select(path =>
            $"  {path}: {DisplayInherited(path.Split('.'))}")));
        if (mode == "Quick")
        {
            return this.starter;
        }

        string[] options = mode == "Guided" ? Guided : [.. WizardField.Sections.Select(field => field.Name)];
        while (true)
        {
            var choice = this.ui.Ask($"{mode} setup — {this.workflow}", [.. options, "Continue", "Back"]);
            if (choice == "Back")
            {
                return null;
            }
            if (choice == "Continue")
            {
                try
                {
                    return GenerateCandidate();
                }
                catch (Exception ex) when (ex is GitVersionException or YamlException or ArgumentException or FormatException or InvalidOperationException)
                {
                    this.ui.Show($"Please revise the configuration. {ex.Message}");
                    continue;
                }
            }

            var path = choice.Split('.');
            EditField(WizardField.At(path), path);
        }
    }

    private string GenerateCandidate()
    {
        if (this.editing)
        {
            var yaml = ConfigurationSerializer.SerializeOverrides(this.changes);
            this.resolver.Resolve(yaml);
            return yaml;
        }

        return this.changes.Count == 0 ? this.starter
            : ConfigurationStarter.Generate(this.workflow, this.resolver, this.changes);
    }

    private void EditField(WizardField field, string[] path)
    {
        if (field.IsMap)
        {
            EditMap(field, path);
        }
        else if (field.IsGroup)
        {
            var fields = field.Fields(path[0]).OrderBy(item => item.Name, StringComparer.Ordinal).ToArray();
            while (true)
            {
                var choice = this.ui.Ask(string.Join('.', path), [.. fields.Select(item => item.Name), "Back"]);
                if (choice == "Back")
                {
                    return;
                }
                EditField(fields.Single(item => item.Name == choice), [.. path, choice]);
            }
        }
        else
        {
            EditValue(field, path);
        }
    }

    private void EditMap(WizardField field, string[] path)
    {
        while (true)
        {
            IEnumerable<string> names = path[1] == "branches"
                ? this.inherited.Branches.Keys : this.inherited.MergeMessageFormats.Keys;
            var keys = names.Union(this.changes
                .Where(edit => edit.Path.Length >= 3 && edit.Path[1] == path[1])
                .Select(edit => edit.Path[2]));
            var choice = this.ui.Ask(string.Join('.', path), [.. keys.Select(key => $"Edit {key}"), "Add entry", "Back"]);
            if (choice == "Back")
            {
                return;
            }
            var name = choice == "Add entry" ? this.ui.Input("Entry name") : choice[5..];
            if (!string.IsNullOrWhiteSpace(name))
            {
                EditField(field.Entry(name), [.. path, name]);
            }
        }
    }

    private void EditValue(WizardField field, string[] path)
    {
        var type = Nullable.GetUnderlyingType(field.Type) ?? field.Type;
        string[] options = type switch
        {
            { IsEnum: true } => Enum.GetNames(type),
            _ when type == typeof(bool) => ["true", "false"],
            _ => ["Enter value"]
        };
        if ((field.Type == typeof(string) || Nullable.GetUnderlyingType(field.Type) != null) && path[1] != "merge-message-formats")
        {
            options = [.. options, "Set null"];
        }

        var title = string.Join('.', path);
        this.ui.Show($"{title}\n{field.Description}\nInherited: {DisplayInherited(path)}\nOverride: {DisplayOverride(path)}");
        while (true)
        {
            var selected = this.ui.Ask(title, [.. options, "Use inherited value", "Back"]);
            switch (selected)
            {
                case "Back":
                    return;
                case "Use inherited value":
                    this.changes.RemoveAll(edit => edit.Path.SequenceEqual(path));
                    return;
                case "Enter value":
                    if (TryEnterValue(type, path))
                    {
                        return;
                    }
                    break;
                case "Set null":
                    Set(path, null);
                    return;
                default:
                    Set(path, type == typeof(bool) ? bool.Parse(selected) : selected);
                    return;
            }
        }
    }

    private bool TryEnterValue(Type type, string[] path)
    {
        var prompt = type switch
        {
            { IsArray: true } => "Strategy list, e.g. [Fallback, TaggedCommit]",
            _ when type == typeof(HashSet<string>) => "YAML list, e.g. [first, second] or []",
            _ => "Value"
        };
        var input = this.ui.Input(prompt);
        if (input is null)
        {
            return true;
        }

        try
        {
            object value = type switch
            {
                _ when type.IsArray || type == typeof(HashSet<string>) => ParseList(input),
                _ when type == typeof(int) => int.Parse(input, CultureInfo.InvariantCulture),
                _ => input
            };
            Set(path, value);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or YamlException or ArgumentException)
        {
            this.ui.Show(ex.Message);
            return false;
        }
    }

    private IList ParseList(string input)
    {
        if (!input.TrimStart().StartsWith('['))
        {
            throw new FormatException("Enter a YAML list in square brackets.");
        }
        return this.serializer.Deserialize<List<object?>>(input);
    }

    private string DisplayInherited(string[] path)
    {
        var value = WizardOverride.Inherited(this.inherited, path);
        return value switch
        {
            null => "(unset)",
            Enum item => item.ToString(),
            HashSet<string> items => ConfigurationSerializer.SerializeLegacy(items.ToList()).TrimEnd(),
            _ => ConfigurationSerializer.SerializeLegacy(value).TrimEnd()
        };
    }

    private string DisplayOverride(string[] path)
    {
        var edit = this.changes.Find(item => item.Path.SequenceEqual(path));
        if (edit == null)
        {
            return "(unset)";
        }
        return edit.Value is null ? "null" : ConfigurationSerializer.SerializeLegacy(edit.Value).TrimEnd();
    }

    private void Set(string[] path, object? value)
    {
        var index = this.changes.FindIndex(edit => edit.Path.SequenceEqual(path));
        if (index < 0)
        {
            this.changes.Add(new(path, value));
        }
        else
        {
            this.changes[index] = new(path, value);
        }
    }
}
