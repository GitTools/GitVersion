using GitVersion.Configuration;
using GitVersion.Testing.Extensions;
using LibGit2Sharp;

namespace GitVersion.App.Tests;

[TestFixture]
[NonParallelizable]
public class WizardFeatureTests
{
    private DirectoryInfo directory = null!;
    private readonly ConfigurationResolver resolver = new(new ConfigurationSerializer());

    [SetUp]
    public void SetUp() => this.directory = Directory.CreateTempSubdirectory("gitversion-features-");

    [TearDown]
    public void TearDown() => this.directory.Delete(true);

    private string FileName => Path.Combine(this.directory.FullName, "GitVersion.yml");

    private ExecutionResults Execute(string command) =>
        GitVersionHelper.ExecuteIn(this.directory.FullName, " config " + command, false,
            new("GITVERSION_CONFIGURATION_VERSION", "v7"), new("GITVERSION_ARGUMENT_PARSER_VERSION", "v7"));

    private static WizardPrompts Answers(List<string> messages, params string[] answers)
    {
        var queue = new Queue<string>(answers);
        return new WizardPrompts((title, choices) =>
        {
            queue.Count.ShouldBeGreaterThan(0, title + string.Join("\n", messages));
            var selected = queue.Dequeue();
            choices.ShouldContain(selected, title + string.Join("\n", messages));
            return selected;
        }, _ => queue.Dequeue(), messages.Add);
    }

    [Test]
    public void ReviewShowsDiffEffectiveConfigurationAndVersionBeforeSaving()
    {
        var messages = new List<string>();
        var prompts = Answers(messages, "Guided", "calculation.tag-prefix", "Enter value", "new", "Continue",
            "View changes", "View effective configuration", "Calculate version", ConfigurationStarter.Print) with
        {
            Calculate = config => "Version for " + config.TagPrefixPattern
        };
        var result = ConfigurationWizard.EditExisting(FileName, "calculation:\n  tag-prefix: old\n", this.resolver, prompts);

        result.ShouldNotBeNull();
        result.Output.ShouldBeNull();
        result.Replace.ShouldBeFalse();
        messages.ShouldContain(message => message.Contains("-   tag-prefix: old") && message.Contains("+   tag-prefix: new"));
        messages.ShouldContain(message => message.Contains("branches:") && message.Contains("tag-prefix: new"));
        messages.ShouldContain("Version for new");
        result.Yaml.ShouldNotContain("branches:");
        File.Exists(FileName).ShouldBeFalse();
    }

    [Test]
    public void InitReviewRecoversFromUnavailableRepository()
    {
        var messages = new List<string>();
        var prompts = Answers(messages, "Quick", "GitFlow/v1", ConfigurationStarter.Print, "View changes",
            "View effective configuration", "Calculate version", "Print") with
        {
            Calculate = _ => throw new DirectoryNotFoundException("No repository")
        };
        var result = ConfigurationStarter.RunWizard(this.resolver, [ConfigurationStarter.Print], prompts);
        result!.Yaml.ShouldBe("workflow: GitFlow/v1\n");
        messages.ShouldContain(message => message.Contains("+ workflow: GitFlow/v1"));
        messages.ShouldContain(message => message.Contains("No repository"));
    }

    [Test]
    public void PreviewUsesLocalHistoryAndDraftWithoutLoadingOrWritingConfiguration()
    {
        using var fixture = new EmptyRepositoryFixture();
        fixture.Repository.MakeATaggedCommit("1.2.3");
        fixture.Repository.CreateBranch("feature/issue.123");
        var path = Path.Combine(fixture.RepositoryPath, "GitVersion.yml");
        File.WriteAllText(path, "workflow: broken");
        var preview = new WizardRepository(fixture.RepositoryPath);
        preview.Branches().ShouldContain("feature/issue.123");
        var version = preview.Calculate(this.resolver.Resolve("workflow: GitHubFlow/v1"));
        version.ShouldContain("1.2.3");
        File.ReadAllText(path).ShouldBe("workflow: broken");
        Directory.Exists(Path.Combine(fixture.RepositoryPath, ".git", "gitversion_cache")).ShouldBeFalse();
    }

    [Test]
    public void DiscoveryAddsOnlyTheSelectedLiteralBranch()
    {
        var messages = new List<string>();
        var prompts = Answers(messages, "Advanced", "GitHubFlow/v1", "calculation", "branches", "Discover local branches",
            "Branch feature/a.b", "Back", "Back", "Back", "Continue", ConfigurationStarter.Print, "Print") with
        {
            Branches = () => ["feature/a.b", "other"]
        };
        var result = ConfigurationStarter.RunWizard(this.resolver, [ConfigurationStarter.Print], prompts);
        var resolved = this.resolver.Resolve(result!.Yaml);
        resolved.Branches["feature/a.b"].RegularExpression.ShouldBe(@"^feature/a\.b$");
        result.Yaml.ShouldNotContain("other");
    }

    [Test]
    public void SwitchingWorkflowsKeepsAdvancedChangesAndSearchFindsDottedKeys()
    {
        var original = "workflow: GitFlow/v1 # selected\ncalculation:\n  merge-message-formats:\n    team.merge: old\n";
        var prompts = Answers([], "Switch workflow", "GitHubFlow/v1", "Advanced", "Search", "TEAM.MERGE",
            "calculation.merge-message-formats.team.merge", "Enter value", "new", "Continue", "Save");
        var result = ConfigurationWizard.EditExisting(FileName, original, this.resolver, prompts);
        result!.Yaml.ShouldBe(original.Replace("GitFlow/v1", "GitHubFlow/v1").Replace("old", "new"));
    }

    [Test]
    public void InitializationCanChangeWorkflowsWithoutDroppingAnswers()
    {
        var prompts = Answers([], "Guided", "GitFlow/v1", "calculation.tag-prefix", "Enter value", "build",
            "Switch workflow", "GitHubFlow/v1", "Continue", ConfigurationStarter.Print, "Print");
        var result = ConfigurationStarter.RunWizard(this.resolver, [ConfigurationStarter.Print], prompts);
        result!.Yaml.ShouldContain("GitHubFlow/v1");
        result.Yaml.ShouldContain("tag-prefix: build");
        result.Yaml.ShouldNotContain("GitFlow/v1");
    }

    [Test]
    public void NullListItemIsRejectedBeforeReopeningTheList()
    {
        const string original = "calculation:\n  ignore:\n    paths: [docs]\n";
        var messages = new List<string>();
        var prompts = Answers(messages, "Advanced", "calculation", "ignore", "paths", "Enter value", "[null]",
            "Edit list", "1. docs", "Edit", "src", "Apply", "Back", "Back", "Continue", "Save");
        var result = ConfigurationWizard.EditExisting(FileName, original, this.resolver, prompts);
        messages.ShouldContain("List items cannot be null.");
        result!.Yaml.ShouldBe(original.Replace("[docs]", "[src]"));
    }

    [Test]
    public void ListEditorBackDiscardsUnappliedChanges()
    {
        const string original = "calculation:\n  ignore:\n    paths: [docs]\n";
        var prompts = Answers([], "Advanced", "calculation", "ignore", "paths", "Edit list", "Clear", "Back",
            "Back", "Back", "Continue");
        ConfigurationWizard.EditExisting(FileName, original, this.resolver, prompts)!.Yaml.ShouldBe(original);
    }

    [Test]
    public void ListEditorAddsEditsMovesAndRemovesItems()
    {
        var prompts = Answers([], "Advanced", "calculation", "ignore", "paths", "Edit list", "Add item", "src",
            "2. src", "Move up", "1. src", "Edit", "lib", "2. docs", "Remove", "Apply", "Back", "Back", "Continue", "Save");
        var original = "calculation:\n  ignore:\n    paths: [docs] # paths\n";
        var result = ConfigurationWizard.EditExisting(FileName, original, this.resolver, prompts);
        result!.Yaml.ShouldBe(original.Replace("[docs]", "[lib]"));
    }

    [Test]
    public void RenameAndRemoveNamedEntries()
    {
        var prompts = Answers([], "Advanced", "calculation", "merge-message-formats", "Rename entry", "Entry old",
            "renamed", "Remove entry", "Entry other", "Remove", "Back", "Back", "Continue", "Save");
        var original = "calculation:\n  merge-message-formats:\n    old: first # keep\n    other: second\n";
        var result = ConfigurationWizard.EditExisting(FileName, original, this.resolver, prompts);
        result!.Yaml.ShouldContain("renamed: first # keep");
        result.Yaml.ShouldNotContain("other:");
        result.Yaml.ShouldNotContain("old:");
    }

    [Test]
    public void SearchAndCancelledSaveAsKeepTheDraft()
    {
        var messages = new List<string>();
        var prompts = Answers(messages, "Guided", "Search", "no matches here", "Search", ":back", "calculation.tag-prefix",
            "Enter value", "test", "Continue", "Save as", ":back", "View changes", "Cancel");
        ConfigurationWizard.EditExisting(FileName, "workflow: GitFlow/v1\n", this.resolver, prompts).ShouldBeNull();
        messages.ShouldContain("No matching settings.");
        messages.ShouldContain(message => message.Contains("+   tag-prefix: test"));
    }

    [Test]
    public void RemovingExplicitSettingPrunesOnlyEmptyAncestors()
    {
        const string original = "# before\ncalculation:\n  branches:\n    main:\n      increment: Patch\noutput:\n  update-build-number: false # keep\n";
        var result = ConfigurationWizard.Script(original, null, [], ["calculation.branches.main.increment"], this.resolver);
        result.ShouldBe("# before\noutput:\n  update-build-number: false # keep\n");
    }

    [Test]
    public void BlockListReorderingPreservesQuotedItemsAndTheirComments()
    {
        const string original = "calculation:\n  ignore:\n    paths:\n      - 'docs' # documentation\n      - tests # keep\n";
        var result = ConfigurationWizard.Script(original, null, ["calculation.ignore.paths=[tests,docs,lib]"], [], this.resolver);
        result.ShouldBe("calculation:\n  ignore:\n    paths:\n      - tests # keep\n      - 'docs' # documentation\n      - lib\n");
    }

    [Test]
    public void EscapedDotsAndEqualsArePartOfTheKeyAndValue()
    {
        var result = ConfigurationWizard.Script(null, "GitFlow/v1", [@"calculation.merge-message-formats.team\.merge=^x=y$"], [], this.resolver);
        this.resolver.Resolve(result).MergeMessageFormats["team.merge"].ShouldBe("^x=y$");
    }

    [Test]
    public void EscapedDotsInBranchNamesSurviveAssignmentAndRemoval()
    {
        const string prefix = @"calculation.branches.release/1\.2\.3.";
        var yaml = ConfigurationWizard.Script(null, "GitFlow/v1",
            [prefix + "regex=^release/", prefix + "source-branches=[main]", prefix + "label=rc"], [], this.resolver);
        this.resolver.Resolve(yaml).Branches["release/1.2.3"].Label.ShouldBe("rc");
        var updated = ConfigurationWizard.Script(yaml, null, [], [prefix + "label"], this.resolver);
        updated.ShouldContain("release/1.2.3");
        updated.ShouldNotContain("label:");
    }

    [Test]
    public void ScriptedListAndBranchRulesRemainSparse()
    {
        var result = ConfigurationWizard.Script(null, "GitHubFlow/v1",
            ["calculation.strategies=[Fallback,TaggedCommit]", "calculation.branches.feature.source-branches=[main]",
                "output.branches.main.pre-release-weight=42", "calculation.label=null"], [], this.resolver);
        result.ShouldContain("pre-release-weight: 42");
        result.ShouldContain("label: null");
        result.ShouldNotContain("regex:");
        result.ShouldContain("TaggedCommit");
        this.resolver.Resolve(result).Branches["feature"].SourceBranches.ShouldContain("main");
    }

    [Test]
    public void InteractiveSaveAsUsesTargetDirectoryAndLeavesSourceUnchanged()
    {
        const string original = "workflow: GitFlow/v1\n";
        File.WriteAllText(FileName, original);
        using var host = CliHost.CreateCliHostBuilder(["config", "edit"]).Build();
        var executor = host.Services.GetRequiredService<ConfigurationWizardExecutor>();
        var prompts = Answers([], "Guided", "Search", "tag-prefix", "calculation.tag-prefix", "Enter value", "release",
            "Continue", "Save as", "candidate.yml");
        executor.RunEditor(prompts, this.directory.FullName, null).ShouldBe(0);
        File.ReadAllText(FileName).ShouldBe(original);
        File.ReadAllText(Path.Combine(this.directory.FullName, "candidate.yml")).ShouldContain("tag-prefix: release");
    }

    [Test]
    public void ScriptedOverridesSupportStdoutSaveAsAndInPlace()
    {
        var init = Execute("init --workflow GitFlow/v1 --set calculation.next-version=2.0.0 --set output.update-build-number=false --output GitVersion.yml");
        init.ExitCode.ShouldBe(0, init.Output);
        var original = File.ReadAllText(FileName);
        original.ShouldContain("update-build-number: false");
        const string command = "edit --workflow GitHubFlow/v1 --unset calculation.next-version --set calculation.tag-prefix=release";
        var preview = Execute(command);
        preview.ExitCode.ShouldBe(0, preview.Output);
        preview.StandardOutput!.ShouldContain("GitHubFlow/v1");
        preview.StandardOutput!.ShouldNotContain("next-version");
        preview.StandardOutput!.ShouldContain("update-build-number: false");
        File.ReadAllText(FileName).ShouldBe(original);
        Execute(command + " --output copy.yml").ExitCode.ShouldBe(0);
        File.ReadAllText(FileName).ShouldBe(original);
        var conflict = Execute(command + " --output copy.yml");
        conflict.ExitCode.ShouldBe(1);
        conflict.StandardError!.ShouldContain("different --output");
        conflict.StandardError!.ShouldNotContain("--force");
        Execute(command + " --in-place").ExitCode.ShouldBe(0);
        File.ReadAllText(FileName).ShouldBe(File.ReadAllText(Path.Combine(this.directory.FullName, "copy.yml")));
        Execute("validate").ExitCode.ShouldBe(0);
    }

    [TestCase("output.update-build-number", "maybe")]
    [TestCase("output.branches.main.pre-release-weight", "9999999999999999")]
    [TestCase("calculation.ignore.paths", "docs")]
    public void InvalidAssignmentsIdentifyTheSetting(string path, string value)
    {
        var result = Execute($"init --workflow GitFlow/v1 --set {path}={value} --output GitVersion.yml");
        result.ExitCode.ShouldNotBe(0);
        result.StandardError!.ShouldContain($"Invalid value for --set '{path}'");
        File.Exists(FileName).ShouldBeFalse();
    }

    [TestCase("edit --set calculation.invalid=x --in-place")]
    [TestCase("edit --set calculation.next-version=invalid --in-place")]
    [TestCase("edit --unset calculation.tag-prefix --in-place")]
    [TestCase("edit --set calculation.tag-prefix=x --in-place --output other.yml")]
    [TestCase("init --set calculation.tag-prefix=x")]
    public void InvalidScriptsLeaveFilesAlone(string command)
    {
        const string yaml = "workflow: GitFlow/v1\n";
        File.WriteAllText(FileName, yaml);
        Execute(command).ExitCode.ShouldNotBe(0);
        File.ReadAllText(FileName).ShouldBe(yaml);
        this.directory.GetFiles().Length.ShouldBe(1);
    }

    [Test]
    public void InPlacePreservesBomCrLfIndentationCommentsAndQuotes()
    {
        const string yaml = "# header\r\nworkflow: GitFlow/v1 # note\r\ncalculation:\r\n    tag-prefix: 'old' # version\r\n    ignore:\r\n        paths: [docs, tests]";
        File.WriteAllText(FileName, yaml, System.Text.Encoding.UTF8);
        var expected = File.ReadAllBytes(FileName);
        var result = Execute("edit --set calculation.tag-prefix=new --in-place");
        result.ExitCode.ShouldBe(0, result.Output);
        var bytes = File.ReadAllBytes(FileName);
        bytes.Length.ShouldBe(expected.Length);
        System.Text.Encoding.UTF8.GetString(bytes).ShouldBe("\uFEFF" + yaml.Replace("old", "new"));
    }

    [TestCase("calculation: {label: old, tag-prefix: v} # keep\n")]
    [TestCase("calculation:\n  label: old # keep\n")]
    public void OnlyTheEditedScalarChanges(string original)
    {
        var yaml = ConfigurationWizard.Script(original, null, ["calculation.label=new"], [], this.resolver);
        yaml.ShouldBe(original.Replace("old", "new"));
    }
}
