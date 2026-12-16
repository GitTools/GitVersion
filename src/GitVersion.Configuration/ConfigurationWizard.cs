using System.Globalization;
using SharpYaml;
using Map = System.Collections.Generic.Dictionary<object, object?>;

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
    private readonly Map inherited;
    private readonly Map changes = [];
    private readonly WizardPrompts ui;
    private readonly ConfigurationResolver resolver;
    private readonly string workflow;
    private readonly string starter;

    internal ConfigurationWizard(string workflow, ConfigurationResolver resolver, WizardPrompts ui)
    {
        this.workflow = workflow;
        this.resolver = resolver;
        this.ui = ui;
        this.starter = $"workflow: {workflow}\n";
        var defaults = resolver.Resolve(this.starter);
        this.inherited = this.serializer.Deserialize<Map>(this.serializer.Serialize(defaults));
    }

    internal string? Edit(string mode)
    {
        this.ui.Show($"Inherited from {this.workflow}\n" + string.Join("\n", Guided.Select(path =>
            $"  {path}: {Display(this.inherited, path.Split('.'))}")));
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
                    if (this.changes.Count == 0)
                    {
                        return this.starter;
                    }
                    var yaml = ConfigurationSerializer.SerializeDocument(new Map(this.changes) { ["workflow"] = this.workflow });
                    this.resolver.Resolve(yaml);
                    return yaml;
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
            var keys = Keys(this.inherited, path).Union(Keys(this.changes, path));
            if (field.Type.GenericTypeArguments[1] == typeof(BranchConfiguration))
            {
                keys = keys.Union(Keys(this.inherited, ["calculation", "branches"]))
                    .Union(Keys(this.changes, ["calculation", "branches"]));
            }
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
        if ((field.Type == typeof(string) || Nullable.GetUnderlyingType(field.Type) != null) && path[^2] != "merge-message-formats")
        {
            options = [.. options, "Set null"];
        }

        var title = string.Join('.', path);
        this.ui.Show($"{title}\n{field.Description}\nInherited: {Display(this.inherited, path)}\nOverride: {Display(this.changes, path)}");
        while (true)
        {
            var selected = this.ui.Ask(title, [.. options, "Use inherited value", "Back"]);
            switch (selected)
            {
                case "Back":
                    return;
                case "Use inherited value":
                    Remove(this.changes, path);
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

    private object ParseList(string input)
    {
        var document = this.serializer.Deserialize<Map>($"items: {input}");
        return document.Count == 1 && document.GetValueOrDefault("items") is IList list
            ? list : throw new FormatException("Enter a YAML list in square brackets.");
    }

    private static object? Lookup(Map root, string[] path) =>
        path.Aggregate<string, object?>(root, (current, key) => (current as Map)?.GetValueOrDefault(key));

    private static IEnumerable<string> Keys(Map root, string[] path) =>
        (Lookup(root, path) as Map)?.Keys.Cast<string>() ?? [];

    private static string Display(Map root, string[] path)
    {
        if (Lookup(root, path[..^1]) is not Map parent || !parent.TryGetValue(path[^1], out var value))
        {
            return "(unset)";
        }
        return value is null ? "null" : ConfigurationSerializer.SerializeLegacy(value).TrimEnd();
    }

    private void Set(string[] path, object? value)
    {
        var parent = this.changes;
        foreach (var key in path[..^1])
        {
            if (!parent.ContainsKey(key))
            {
                parent[key] = new Map();
            }
            parent = (Map)parent[key]!;
        }
        parent[path[^1]] = value;
    }

    private static void Remove(Map parent, ReadOnlySpan<string> path)
    {
        if (path.Length > 1)
        {
            if (parent.GetValueOrDefault(path[0]) is not Map child)
            {
                return;
            }
            Remove(child, path[1..]);
            if (child.Count > 0)
            {
                return;
            }
        }
        parent.Remove(path[0]);
    }
}
