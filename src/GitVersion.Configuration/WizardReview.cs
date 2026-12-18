namespace GitVersion.Configuration;

internal static class WizardReview
{
    internal static string Choose(WizardPrompts ui, ConfigurationResolver resolver, string before, string yaml, params string[] actions)
    {
        while (true)
        {
            var choice = ui.Ask("Review configuration", [.. actions, "View changes", "View effective configuration", "Calculate version"]);
            switch (choice)
            {
                case "View changes":
                    ui.Show(Diff(before, yaml));
                    break;
                case "View effective configuration":
                    ui.Show(new ConfigurationSerializer().Serialize(resolver.Resolve(yaml)));
                    break;
                case "Calculate version":
                    try
                    {
                        ui.Show(ui.Calculate(resolver.Resolve(yaml)));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        ui.Show($"Could not calculate the version. {ex.Message}");
                    }
                    break;
                default:
                    return choice;
            }
        }
    }

    // Bound the lookahead instead of allocating a matrix for large YAML files.
    internal static string Diff(string before, string after)
    {
        var left = Lines(before);
        var right = Lines(after);
        var result = new System.Text.StringBuilder("--- original\n+++ candidate\n");
        var i = 0;
        var j = 0;
        while (i < left.Length && j < right.Length)
        {
            if (left[i] == right[j])
            {
                result.Append("  ").AppendLine(left[i++]);
                j++;
                continue;
            }

            var (remove, add) = FindAnchor(left, i, right, j);
            for (var n = 0; n < remove; n++)
            {
                result.Append("- ").AppendLine(left[i++]);
            }
            for (var n = 0; n < add; n++)
            {
                result.Append("+ ").AppendLine(right[j++]);
            }
        }
        foreach (var line in left.Skip(i))
        {
            result.Append("- ").AppendLine(line);
        }
        foreach (var line in right.Skip(j))
        {
            result.Append("+ ").AppendLine(line);
        }
        return result.ToString();
    }

    private static string[] Lines(string text) => text.Length == 0 ? [] : text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    private static (int Remove, int Add) FindAnchor(string[] left, int i, string[] right, int j)
    {
        for (var distance = 1; distance <= 32; distance++)
        {
            for (var remove = 0; remove <= distance && i + remove < left.Length; remove++)
            {
                var add = distance - remove;
                if (j + add < right.Length && left[i + remove] == right[j + add])
                {
                    return (remove, add);
                }
            }
        }
        return (1, 1);
    }
}
