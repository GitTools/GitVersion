using System.Text.Json;
using GitVersion.Configuration;

namespace GitVersion.App.Tests;

[TestFixture]
public class ConfigurationInitWizardTests
{
    [Test]
    public void AdvancedCanWriteEveryPublishedSetting()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "GitVersion.configuration.json")));
        Visit(schema.RootElement, schema.RootElement, []);
    }

    private static void Visit(JsonElement root, JsonElement node, List<string> path)
    {
        if (node.TryGetProperty("$ref", out var reference))
        {
            node = root.GetProperty("$defs").GetProperty(reference.GetString()!.Split('/')[^1]);
        }
        if (node.TryGetProperty("properties", out var properties))
        {
            foreach (var property in properties.EnumerateObject())
            {
                if (path.Count == 0 && property.Name == "workflow")
                {
                    continue;
                }
                Visit(root, property.Value, [.. path, property.Name]);
            }
            return;
        }
        if (node.TryGetProperty("additionalProperties", out var entry) && entry.ValueKind == JsonValueKind.Object)
        {
            Visit(root, entry, [.. path, path[^1] == "branches" ? "main" : "my.format"]);
            return;
        }

        AssertSettingRoundTrips(node, path);
    }

    private static void AssertSettingRoundTrips(JsonElement node, List<string> path)
    {
        var steps = new List<string> { "Advanced", "GitHubFlow/v1" };
        foreach (var name in path)
        {
            if (name == "my.format")
            {
                steps.Add("Add entry");
            }
            steps.Add(name == "main" ? "Edit main" : name);
        }

        steps.AddRange(Example(node, path[^1]));
        steps.AddRange(Enumerable.Repeat("Back", path.Count - 1));
        steps.AddRange(["Continue", "GitVersion.yml", "Create"]);

        var messages = new List<string>();
        var result = Run(messages, [.. steps]);
        messages.ShouldContain(text => text.Contains("Inherited:", StringComparison.Ordinal), string.Join(".", path));
        // Change an unrelated setting in the other section, then verify the
        // original explicit value survived loading and saving the edit draft.
        var serializer = new ConfigurationSerializer();
        var original = serializer.Deserialize<Dictionary<object, object?>>(result!.Yaml);
        var answers = new Queue<string>(path[0] == "calculation"
            ? ["Guided", "output.update-build-number", "false", "Continue", "Save"]
            : ["Guided", "calculation.tag-prefix", "Enter value", "release", "Continue", "Save"]);
        var edited = ConfigurationWizard.EditExisting("GitVersion.yml", result.Yaml, new ConfigurationResolver(serializer),
            new WizardPrompts((_, choices) =>
            {
                var answer = answers.Dequeue();
                choices.ShouldContain(answer);
                return answer;
            }, _ => answers.Dequeue(), messages.Add));
        answers.ShouldBeEmpty();
        var document = serializer.Deserialize<Dictionary<object, object?>>(edited!.Yaml);
        ConfigurationSerializer.SerializeLegacy(document[path[0]]!).ShouldBe(ConfigurationSerializer.SerializeLegacy(original[path[0]]!));
        object? value = document;
        foreach (var name in path)
        {
            value = ((Dictionary<object, object?>)value!)[name];
        }
        value.ShouldNotBeNull(string.Join(".", path));
    }

    private static string[] Example(JsonElement node, string name)
    {
        if (node.TryGetProperty("enum", out var choices))
        {
            return [choices.EnumerateArray().First(item => item.ValueKind == JsonValueKind.String).GetString()!];
        }

        var types = node.GetProperty("type");
        var type = types.ValueKind == JsonValueKind.Array
            ? types.EnumerateArray().First(item => item.GetString() != "null").GetString()
            : types.GetString();
        return type switch
        {
            "boolean" => ["false"],
            "integer" => ["Enter value", "42"],
            "array" => ["Enter value", name == "strategies" ? "[Fallback]" : "[]"],
            "string" => ["Enter value", name switch
            {
                "commits-before" => "2026-01-01T00:00:00Z",
                "next-version" => "2.0.0",
                _ => "sample"
            }],
            _ => throw new InvalidOperationException(name)
        };
    }

    [TestCase("GitFlow/v1")]
    [TestCase("GitHubFlow/v1")]
    [TestCase("TrunkBased/preview1")]
    public void BuilderDefaultsMatchThePublishedWorkflow(string workflow)
    {
        var serializer = new ConfigurationSerializer();
        var resolved = new ConfigurationResolver(serializer).Resolve($"workflow: {workflow}");
        var built = ConfigurationStarter.Build(workflow);
        serializer.Serialize(built).ShouldBe(serializer.Serialize(resolved));
    }

    [Test]
    public void ExplicitDefaultAndEmptyListSurviveWithoutInferredBranchRules()
    {
        var result = Run([], "Advanced", "GitHubFlow/v1", "calculation", "branches", "Edit main",
            "increment", "Patch", "is-source-branch-for", "Enter value", "[release]", "Back",
            "Edit release", "source-branches", "Enter value", "[]", "Back", "Back", "Back",
            "output", "update-build-number", "true", "Back", "Continue", "GitVersion.yml", "Create");

        var serializer = new ConfigurationSerializer();
        var resolved = new ConfigurationResolver(serializer).Resolve(result!.Yaml);
        resolved.Branches["release"].SourceBranches.ShouldContain("main");
        result.Yaml.ShouldContain("increment: Patch");
        result.Yaml.ShouldContain("source-branches: []");
        result.Yaml.ShouldContain("update-build-number: true");
        result.Yaml.ShouldNotContain("regex:");
        result.Yaml.ShouldNotContain("tag-prefix:");
    }

    [Test]
    public void BuilderNormalizesVersionWithoutReplacingExplicitInput()
    {
        WizardOverride[] edits =
        [
            new(["calculation", "semantic-version-format"], "Loose"),
            new(["calculation", "next-version"], "3")
        ];
        var built = ConfigurationStarter.Build("GitFlow/v1", edits);
        built.NextVersion.ShouldBe("3.0");
        var serializer = new ConfigurationSerializer();
        var yaml = ConfigurationStarter.Generate("GitFlow/v1", new ConfigurationResolver(serializer), edits);
        var document = serializer.Deserialize<Dictionary<object, object?>>(yaml);
        var calculation = (Dictionary<object, object?>)document["calculation"]!;
        calculation["next-version"].ShouldBe("3");
    }

    [Test]
    public void BuilderAndSavedFileAgreeOnBranchRulesAndKeepSubsequentDraftsIsolated()
    {
        const string workflow = "GitHubFlow/v1";
        WizardOverride[] edits =
        [
            new(["calculation", "branches", "prevent-increment", "regex"], "^custom/"),
            new(["calculation", "branches", "prevent-increment", "source-branches"], new[] { "main" }),
            new(["calculation", "branches", "prevent-increment", "is-source-branch-for"], new[] { "release" }),
            new(["calculation", "branches", "main", "prevent-increment", "of-merged-branch"], false),
            new(["output", "branches", "prevent-increment", "pre-release-weight"], 17),
            new(["calculation", "ignore", "paths"], new[] { "^docs/" }),
            new(["calculation", "merge-message-formats", "my.format"], "^Merge"),
            new(["calculation", "strategies"], new[] { "Fallback", "TaggedCommit" })
        ];

        var serializer = new ConfigurationSerializer();
        var resolver = new ConfigurationResolver(serializer);
        var built = ConfigurationStarter.Build(workflow, edits);
        var yaml = ConfigurationStarter.Generate(workflow, resolver, edits);
        serializer.Serialize(built).ShouldBe(serializer.Serialize(resolver.Resolve(yaml)));
        built.Branches["release"].SourceBranches.ShouldContain("prevent-increment");
        var fresh = ConfigurationStarter.Build(workflow);
        fresh.Branches.ContainsKey("prevent-increment").ShouldBeFalse();
        fresh.Branches["release"].SourceBranches.ShouldNotContain("prevent-increment");
        fresh.Ignore.Paths.ShouldBeEmpty();
    }

    [Test]
    public void RevertingOneBranchSettingKeepsOnlyItsExplicitSibling()
    {
        var result = Run([], "Advanced", "GitFlow/v1", "calculation", "branches", "Edit main",
            "increment", "Minor", "label", "Enter value", "candidate", "Back", "Back", "Back",
            "Continue", "GitVersion.yml", "Back", "Back", "calculation", "branches", "Edit main",
            "increment", "Use inherited value", "Back", "Back", "Back", "Continue", "GitVersion.yml", "Create");

        result!.Yaml.ShouldContain("label: candidate");
        result.Yaml.ShouldNotContain("increment:");
        result.Yaml.ShouldNotContain("output:");
    }

    [Test]
    public void GuidedShowsDefaultsAndRemovesOverridesWithoutWritingEmptySections()
    {
        var messages = new List<string>();
        var result = Run(messages, "Guided", "GitHubFlow/v1", "calculation.tag-prefix", "Enter value", "test-",
            "calculation.tag-prefix", "Use inherited value", "output.update-build-number", "false",
            "Continue", "GitVersion.yml", "Create");
        messages.ShouldContain(text => text.Contains("[vV]?", StringComparison.Ordinal));
        messages.ShouldContain(text => text.Contains("Override: test-", StringComparison.Ordinal));
        result!.Yaml.ShouldNotContain("calculation");
        result.Yaml.ShouldContain("update-build-number: false");
    }

    [Test]
    public void AdvancedCombinesNestedOptionsSequencesAndCustomKeys()
    {
        var result = Run([], "Advanced", "GitHubFlow/v1", "calculation",
            "branches", "Edit main", "increment", "Minor", "prevent-increment", "of-merged-branch", "false",
            "Back", "Back", "Back", "ignore", "paths", "Enter value", "['^docs/', '^tests/']", "Back",
            "merge-message-formats", "Add entry", "custom.format", "Enter value", "^Merge (?<SourceBranch>.*)$", "Back",
            "strategies", "Enter value", "[Fallback, TaggedCommit]", "Back",
            "output", "branches", "Edit main", "pre-release-weight", "Enter value", "123", "Back", "Back", "Back",
            "Continue", "GitVersion.yml", "Create");
        var yaml = result!.Yaml;
        yaml.ShouldContain("increment: Minor");
        yaml.ShouldContain("of-merged-branch: false");
        yaml.ShouldContain("^docs/");
        yaml.ShouldContain("custom.format");
        yaml.ShouldContain("TaggedCommit");
        yaml.ShouldContain("pre-release-weight: 123");
        yaml.ShouldNotContain("tag-prefix");
    }

    [Test]
    public void InvalidSequenceAndResolverErrorsAreRecoverable()
    {
        var messages = new List<string>();
        var result = Run(messages, "Advanced", "GitFlow/v1", "calculation", "strategies",
            "Enter value", "wrong", "Enter value", "[Unknown]", "Back", "Continue",
            "calculation", "strategies", "Use inherited value", "Back", "Continue", "GitVersion.yml", "Create");
        messages.ShouldContain(text => text.Contains("square brackets", StringComparison.Ordinal));
        messages.ShouldContain(text => text.Contains("revise", StringComparison.Ordinal));
        result!.Yaml.ShouldBe("workflow: GitFlow/v1\n");
    }

    [Test]
    public void SwitchingWorkflowsKeepsDraftsSeparate()
    {
        var result = Run([], "Guided", "GitFlow/v1", "calculation.next-version", "Enter value", "3.0.0",
            "Continue", "Back", "Back", "GitHubFlow/v1", "Continue", "GitVersion.yml", "Create");
        result!.Yaml.ShouldBe("workflow: GitHubFlow/v1\n");
    }

    [Test]
    public void EmptyLabelAndExplicitNullAreDistinctFromInheriting()
    {
        var result = Run([], "Advanced", "GitFlow/v1", "calculation", "label", "Enter value", "",
            "tag-prefix", "Set null", "Back", "Continue", "GitVersion.yml", "Create");
        var document = new ConfigurationSerializer().Deserialize<Dictionary<object, object?>>(result!.Yaml);
        var calculation = (Dictionary<object, object?>)document["calculation"]!;
        calculation["label"].ShouldBe("");
        calculation["tag-prefix"].ShouldBeNull();
    }

    [Test]
    public void NewBranchCanBeBuiltAcrossMenusAndRevisedAfterPreview()
    {
        var result = Run([], "Advanced", "GitHubFlow/v1", "calculation", "branches", "Add entry", "my.branch",
            "regex", "Enter value", "^custom/", "source-branches", "Enter value", "[main]", "Back", "Back", "Back",
            "Continue", "GitVersion.yml", "Back", "Back", "output", "branches", "Edit my.branch",
            "pre-release-weight", "Enter value", "not a number", "Enter value", "40", "Back", "Back", "Back",
            "Continue", "GitVersion.yml", "Create");
        result!.Yaml.ShouldContain("my.branch");
        result.Yaml.ShouldContain("^custom/");
        result.Yaml.ShouldContain("pre-release-weight: 40");
    }

    [Test]
    public void CancelFromTextPromptDiscardsCandidate() =>
        Run([], "Guided", "GitFlow/v1", "calculation.tag-prefix", "Enter value", ":cancel").ShouldBeNull();

    private static ConfigurationStarter.Candidate? Run(List<string> messages, params string[] answers)
    {
        var queue = new Queue<string>(answers);
        var prompts = new WizardPrompts((title, choices) =>
        {
            var next = queue.Dequeue();
            choices.ShouldContain(next, $"{title}: {string.Join(", ", messages)}");
            return next;
        }, _ => queue.Dequeue(), messages.Add);
        var result = ConfigurationStarter.RunWizard(new ConfigurationResolver(new ConfigurationSerializer()), ["GitVersion.yml"], prompts);
        queue.ShouldBeEmpty();
        return result;
    }
}
