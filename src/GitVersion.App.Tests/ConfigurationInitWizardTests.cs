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
        Visit(schema.RootElement, []);

        void Visit(JsonElement node, List<string> path)
        {
            if (node.TryGetProperty("$ref", out var reference))
            {
                node = schema.RootElement.GetProperty("$defs").GetProperty(reference.GetString()!.Split('/')[^1]);
            }
            if (node.TryGetProperty("properties", out var properties))
            {
                foreach (var property in properties.EnumerateObject())
                {
                    if (path.Count == 0 && property.Name == "workflow")
                    {
                        continue;
                    }
                    Visit(property.Value, [.. path, property.Name]);
                }
                return;
            }
            if (node.TryGetProperty("additionalProperties", out var entry) && entry.ValueKind == JsonValueKind.Object)
            {
                Visit(entry, [.. path, path[^1] == "branches" ? "main" : "my.format"]);
                return;
            }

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
            object? value = new ConfigurationSerializer().Deserialize<Dictionary<object, object?>>(result!.Yaml);
            foreach (var name in path)
            {
                value = ((Dictionary<object, object?>)value!)[name];
            }
            value.ShouldNotBeNull(string.Join(".", path));
        }

        static string[] Example(JsonElement node, string name)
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
