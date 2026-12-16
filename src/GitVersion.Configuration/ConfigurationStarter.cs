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

    internal static Candidate? RunWizard(ConfigurationResolver resolver, List<string> destinations, WizardPrompts ui)
    {
        try
        {
            return new Session(resolver, destinations, ui).Configure();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private sealed class Session(ConfigurationResolver resolver, List<string> destinations, WizardPrompts ui)
    {
        private readonly Dictionary<(string Mode, string Workflow), ConfigurationWizard> drafts = [];
        private readonly List<string> workflows = [.. Workflows];

        internal Candidate Configure()
        {
            var modes = new List<string> { "Quick", "Guided", "Advanced" };
            while (true)
            {
                var mode = Choose("How would you like to set up GitVersion?", modes);
                if (SelectWorkflow(mode) is { } result)
                {
                    return result;
                }
            }
        }

        private Candidate? SelectWorkflow(string mode)
        {
            while (true)
            {
                var workflow = Choose("Which workflow fits your team?", this.workflows, "Back");
                if (workflow == "Back")
                {
                    return null;
                }

                if (!this.drafts.TryGetValue((mode, workflow), out var draft))
                {
                    draft = new ConfigurationWizard(workflow, resolver, ui);
                    this.drafts.Add((mode, workflow), draft);
                }
                if (EditDraft(mode, draft) is { } result)
                {
                    return result;
                }
            }
        }

        private Candidate? EditDraft(string mode, ConfigurationWizard draft)
        {
            while (draft.Edit(mode) is { } yaml)
            {
                var result = Review(yaml);
                if (result != null || mode == "Quick")
                {
                    return result;
                }
            }
            return null;
        }

        private Candidate? Review(string yaml)
        {
            while (true)
            {
                var destination = Choose("Where should the configuration go?", destinations, "Back");
                if (destination == "Back")
                {
                    return null;
                }
                ui.Show($"Preview ({destination})\n{yaml}");
                if (ui.Ask("Apply this configuration?", destination == Print ? "Print" : "Create", "Back") != "Back")
                {
                    return new(destination == Print ? null : destination, yaml);
                }
            }
        }

        private string Choose(string title, List<string> choices, params string[] navigation)
        {
            var selected = ui.Ask(title, [.. choices, .. navigation]);
            if (choices.Remove(selected))
            {
                choices.Insert(0, selected);
            }
            return selected;
        }
    }
}
