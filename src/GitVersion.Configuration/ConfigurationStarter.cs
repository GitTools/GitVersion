namespace GitVersion.Configuration;

internal static class ConfigurationStarter
{
    internal static readonly IReadOnlyDictionary<string, string> Presets = new Dictionary<string, string>
    {
        ["GitFlow/v1"] = "Use develop, release and hotfix branches",
        ["GitHubFlow/v1"] = "Merge short-lived branches into main",
        ["TrunkBased/preview1"] = "Integrate frequently on trunk (preview)"
    };

    internal static IEnumerable<string> Workflows => Presets.Keys;

    internal static string Generate(string workflow, ConfigurationResolver resolver)
    {
        if (!Presets.ContainsKey(workflow))
        {
            throw new WarningException($"Unknown workflow. Choose {string.Join(", ", Workflows)}.");
        }

        var yaml = $"workflow: {workflow}\n";
        resolver.Resolve(yaml);
        return yaml;
    }

    internal const string Print = "Print to stdout";

    internal sealed record Candidate(string? Output, string Yaml);

    internal static Candidate? RunWizard(ConfigurationResolver resolver, List<string> destinations,
        Func<string, string[], string> choose, Action<string, string> preview)
    {
        const string back = "Back";
        const string cancel = "Cancel";
        var workflows = Workflows.ToList();
        while (true)
        {
            var workflow = Choose("Which workflow fits your team?", workflows, cancel);
            if (workflow == cancel)
            {
                return null;
            }

            var yaml = Generate(workflow, resolver);
            while (true)
            {
                var destination = Choose("Where should the configuration go?", destinations, back, cancel);
                if (destination == cancel)
                {
                    return null;
                }
                if (destination == back)
                {
                    break;
                }

                preview(destination, yaml);
                var action = Choose("Apply this configuration?", [destination == Print ? "Print" : "Create"], back, cancel);
                if (action == cancel)
                {
                    return null;
                }
                if (action != back)
                {
                    return new(destination == Print ? null : destination, yaml);
                }
            }
        }

        string Choose(string title, List<string> choices, params string[] navigation)
        {
            var selected = choose(title, [.. choices, .. navigation]);
            if (choices.Remove(selected))
            {
                choices.Insert(0, selected);
            }
            return selected;
        }
    }
}
