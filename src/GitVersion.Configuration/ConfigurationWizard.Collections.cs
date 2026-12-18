using System.Text.RegularExpressions;
using static GitVersion.Configuration.ConfigurationDocumentMapper;

namespace GitVersion.Configuration;

internal sealed partial class ConfigurationWizard
{
    private const string RemoveAction = "Remove";

    private IEnumerable<string> Keys(string map)
    {
        IEnumerable<string> inheritedKeys = map == BranchesPropertyName
            ? this.inherited.Branches.Keys : this.inherited.MergeMessageFormats.Keys;
        return inheritedKeys.Union(ExplicitKeys(map)).Order(StringComparer.Ordinal);
    }

    private IEnumerable<string> ExplicitKeys(string map) => this.changes
        .Where(edit => edit.Path.Length >= 3 && edit.Path[1] == map)
        .Select(edit => edit.Path[2]).Distinct(StringComparer.Ordinal);

    private void Search(string[] options, string mode)
    {
        var query = this.ui.Input("Filter settings by path or description");
        if (query == null)
        {
            return;
        }
        var paths = mode == "Guided" ? options.Select(name => name.Split('.'))
            : WizardField.Sections.SelectMany(field => Leaves(field, [field.Name]));
        var matches = paths.Where(path => string.Join('.', path).Contains(query, StringComparison.OrdinalIgnoreCase)
                || WizardField.At(path).Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(path => string.Join('.', path), StringComparer.Ordinal);
        if (matches.Count == 0)
        {
            this.ui.Show("No matching settings.");
            return;
        }
        var choice = this.ui.Ask("Matching settings", [.. matches.Keys, "Back"]);
        if (matches.TryGetValue(choice, out var selected))
        {
            EditField(WizardField.At(selected), selected);
        }
    }

    private IEnumerable<string[]> Leaves(WizardField field, string[] path)
    {
        if (!field.IsMap && !field.IsGroup)
        {
            yield return path;
            yield break;
        }
        var children = field.IsMap ? Keys(field.Name).Select(field.Entry) : field.Fields(path[0]);
        foreach (var child in children)
        {
            foreach (var leaf in Leaves(child, [.. path, child.Name]))
            {
                yield return leaf;
            }
        }
    }

    private void EditMap(WizardField field, string[] path)
    {
        while (true)
        {
            var choices = Keys(path[1]).Select(key => $"Edit {key}").ToList();
            choices.Add("Add entry");
            if (path[0] == CalculationSectionName && path[1] == BranchesPropertyName)
            {
                choices.Add("Discover local branches");
            }
            if (ExplicitKeys(path[1]).Any())
            {
                choices.AddRange(["Rename entry", "Remove entry"]);
            }
            var choice = this.ui.Ask(string.Join('.', path), [.. choices, "Back"]);
            switch (choice)
            {
                case "Back":
                    return;
                case "Rename entry" or "Remove entry":
                    ChangeEntry(path[1], choice);
                    break;
                case "Discover local branches":
                    Discover();
                    break;
                default:
                    var name = choice == "Add entry" ? this.ui.Input("Entry name") : choice[5..];
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        EditField(field.Entry(name), [.. path, name]);
                    }
                    break;
            }
        }
    }

    private void ChangeEntry(string map, string action)
    {
        var selected = this.ui.Ask($"{action} across sections (explicit settings only)",
            [.. ExplicitKeys(map).Select(key => $"Entry {key}"), "Back"]);
        if (selected == "Back")
        {
            return;
        }
        var key = selected[6..];
        bool Matches(WizardOverride item) => item.Path.Length >= 3 && item.Path[1] == map && item.Path[2] == key;
        if (action == "Remove entry")
        {
            if (this.ui.Ask($"Remove all explicit settings for {key}?", "Back", RemoveAction) == RemoveAction)
            {
                this.changes.RemoveAll(item => Matches(item));
            }
            return;
        }
        var name = this.ui.Input("New entry name");
        if (string.IsNullOrWhiteSpace(name) || Keys(map).Contains(name))
        {
            this.ui.Show("Choose a new, non-empty name.");
            return;
        }
        this.renames.Add(new(map, key, name));
        foreach (var item in this.changes.Where(Matches))
        {
            item.Path[2] = name;
        }
    }

    private void Discover()
    {
        string[] names;
        try
        {
            names = this.ui.Branches();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            this.ui.Show($"Could not discover local branches. {ex.Message}");
            return;
        }
        if (names.Length == 0)
        {
            this.ui.Show("No local branches found.");
            return;
        }
        var choice = this.ui.Ask("Select a local branch to configure", [.. names.Select(name => $"Branch {name}"), "Back"]);
        if (choice == "Back")
        {
            return;
        }
        var name = choice[7..];
        if (!Keys(BranchesPropertyName).Contains(name))
        {
            Set([CalculationSectionName, BranchesPropertyName, name, "regex"], $"^{Regex.Escape(name)}$");
            Set([CalculationSectionName, BranchesPropertyName, name, "source-branches"], new List<object?>());
        }
        string[] path = [CalculationSectionName, BranchesPropertyName, name];
        EditField(WizardField.At(path), path);
    }

    private void EditList(string[] path)
    {
        var current = this.changes.Find(edit => edit.Path.SequenceEqual(path));
        var value = current == null ? WizardOverride.Inherited(this.inherited, path) : current.Value;
        var items = (value as IEnumerable)?.Cast<object>().Select(item => item.ToString()!).ToList() ?? [];
        while (true)
        {
            var choices = items.Select((item, index) => $"{index + 1}. {item}").ToList();
            var choice = this.ui.Ask("List items", [.. choices, "Add item", "Clear", "Apply", "Back"]);
            switch (choice)
            {
                case "Back":
                    return;
                case "Apply":
                    Set(path, items);
                    return;
                case "Clear":
                    items.Clear();
                    break;
                case "Add item":
                    if (this.ui.Input("Item") is { } item)
                    {
                        items.Add(item);
                    }
                    break;
                default:
                    ChangeItem(items, choices.IndexOf(choice));
                    break;
            }
        }
    }

    private void ChangeItem(List<string> items, int index)
    {
        switch (this.ui.Ask(items[index], "Edit", RemoveAction, "Move up", "Move down", "Back"))
        {
            case "Edit":
                items[index] = this.ui.Input("Item") ?? items[index];
                break;
            case RemoveAction:
                items.RemoveAt(index);
                break;
            case "Move up" when index > 0:
                (items[index], items[index - 1]) = (items[index - 1], items[index]);
                break;
            case "Move down" when index < items.Count - 1:
                (items[index], items[index + 1]) = (items[index + 1], items[index]);
                break;
        }
    }
}
