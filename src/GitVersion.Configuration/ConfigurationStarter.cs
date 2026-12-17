namespace GitVersion.Configuration;

internal static class ConfigurationStarter
{
    internal sealed record Preset(string Description, Func<Action<GitVersionConfiguration>, GitVersionConfiguration> Create);

    internal static readonly IReadOnlyDictionary<string, Preset> Presets = new Dictionary<string, Preset>
    {
        ["GitFlow/v1"] = new("Use develop, release and hotfix branches",
            configure => GitFlowConfigurationBuilder.New.Build(configure)),
        ["GitHubFlow/v1"] = new("Merge short-lived branches into main",
            configure => GitHubFlowConfigurationBuilder.New.Build(configure)),
        ["TrunkBased/preview1"] = new("Integrate frequently on trunk (preview)",
            configure => TrunkBasedConfigurationBuilder.New.Build(configure))
    };

    internal static IEnumerable<string> Workflows => Presets.Keys;

    internal static GitVersionConfiguration Build(string workflow, params IReadOnlyList<WizardOverride> changes)
    {
        if (!Presets.TryGetValue(workflow, out var preset))
        {
            throw new WarningException($"Unknown workflow. Choose {string.Join(", ", Workflows)}.");
        }

        // Each preview gets a new builder. Neither a rejected edit nor derived
        // source branches can leak into the next preview.
        return preset.Create(configuration =>
        {
            configuration.Workflow = workflow;
            foreach (var edit in changes)
            {
                edit.Apply(configuration);
            }
        });
    }

    internal static string Generate(string workflow, ConfigurationResolver resolver, params IReadOnlyList<WizardOverride> changes)
    {
        var configuration = Build(workflow, changes);
        var yaml = ConfigurationSerializer.SerializeOverrides(configuration.Workflow!, changes);
        // Verify the exact sparse document using the same loader as config validate.
        resolver.Resolve(yaml);
        return yaml;
    }

    internal const string Print = "Print to stdout";

    internal sealed record Candidate(string? Output, string Yaml, bool Replace = false);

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
                draft.ResumeWorkflow(workflow);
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
                if (WizardReview.Choose(ui, resolver, "", yaml, destination == Print ? "Print" : "Create", "Back") != "Back")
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
