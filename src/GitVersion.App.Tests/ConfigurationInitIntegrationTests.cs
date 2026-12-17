using GitVersion.Configuration;
using GitVersion.Testing.Extensions;
using LibGit2Sharp;

namespace GitVersion.App.Tests;

[TestFixture]
[NonParallelizable]
public class ConfigurationInitIntegrationTests
{
    private DirectoryInfo directory = null!;

    [SetUp]
    public void SetUp() => this.directory = Directory.CreateTempSubdirectory("gitversion-init-");

    [TearDown]
    public void TearDown() => this.directory.Delete(true);

    [TestCase("GitFlow/v1")]
    [TestCase("GitHubFlow/v1")]
    [TestCase("TrunkBased/preview1")]
    public void EmitsMinimalValidConfigurationOutsideGit(string workflow)
    {
        var result = Execute($"config init --workflow {workflow}");
        result.ExitCode.ShouldBe(0, result.Output);
        result.StandardOutput!.TrimEnd().ShouldBe($"workflow: {workflow}");
        this.directory.GetFiles().ShouldBeEmpty();

        var write = Execute($"config init --workflow {workflow} --output \"my config.yml\"");
        write.ExitCode.ShouldBe(0, write.Output);
        write.StandardOutput.ShouldBeEmpty();
        File.ReadAllText(Path.Combine(this.directory.FullName, "my config.yml")).ShouldBe($"workflow: {workflow}\n");
        Execute("config validate --config \"my config.yml\"").ExitCode.ShouldBe(0);
    }

    [TestCase("config init", "--workflow")]
    [TestCase("config init --workflow invalid", "Unknown workflow")]
    [TestCase("config init --workflow GitFlow/v1 --force", "--output")]
    [TestCase("config init --force --output new.yml", "--workflow")]
    public void InvalidOrRedirectedInvocationDoesNotWrite(string command, string message)
    {
        var result = Execute(command);
        result.ExitCode.ShouldNotBe(0);
        result.StandardOutput.ShouldBeEmpty();
        result.StandardError!.ShouldContain(message);
        this.directory.GetFiles().ShouldBeEmpty();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void WizardOffersFileOnlyWhenRootHasNoConfiguration(bool configured)
    {
        this.directory.CreateSubdirectory(".git");
        var child = this.directory.CreateSubdirectory("child");
        var rootFile = Path.Combine(this.directory.FullName, ".GitVersion.yaml");
        if (configured)
        {
            File.WriteAllText(rootFile, "{}");
        }

        AssertWizardDestinations(child, rootFile, configured);
        child.GetFiles().ShouldBeEmpty();
    }

    [Test]
    public void LinkedWorktreeUsesItsOwnConfigurationForInitAndValidation()
    {
        using var fixture = new EmptyRepositoryFixture();
        fixture.Repository.MakeATaggedCommit("1.0.0");
        var branch = fixture.Repository.CreateBranch("feature/linked");
        var worktree = new DirectoryInfo(Path.Combine(this.directory.FullName, "linked"));
        fixture.Repository.Worktrees.Add(branch.CanonicalName, "linked", worktree.FullName, false);
        var primaryFile = Path.Combine(fixture.RepositoryPath, ".GitVersion.yaml");
        File.WriteAllText(primaryFile, "workflow: GitFlow/v1");
        var child = worktree.CreateSubdirectory("src/app");
        var linkedFile = Path.Combine(worktree.FullName, "GitVersion.yml");

        AssertWizardDestinations(worktree, primaryFile, false);
        AssertWizardDestinations(child, primaryFile, false);
        var create = Execute("config init --workflow GitHubFlow/v1 --output GitVersion.yml", worktree.FullName);
        create.ExitCode.ShouldBe(0, create.Output);

        AssertWizardDestinations(child, linkedFile, true);
        var conflict = Execute("config init --workflow GitFlow/v1 --output GitVersion.yml --force", child.FullName);
        conflict.ExitCode.ShouldBe(1, conflict.Output);
        conflict.StandardError!.ShouldContain(linkedFile);
        child.GetFiles().ShouldBeEmpty();
        File.ReadAllText(primaryFile).ShouldBe("workflow: GitFlow/v1");
        File.ReadAllText(linkedFile).ShouldBe("workflow: GitHubFlow/v1\n");
        var validation = Execute("config validate", child.FullName);
        validation.ExitCode.ShouldBe(0, validation.Output);
        validation.Output!.ShouldContain(linkedFile);
    }

    private static void AssertWizardDestinations(DirectoryInfo target, string rootFile, bool configured)
    {
        using var host = CliHost.CreateCliHostBuilder(["config", "init"]).Build();
        var executor = host.Services.GetRequiredService<ConfigurationWizardExecutor>();
        var messages = new List<string>();
        string[] destinations = [];
        var prompts = new WizardPrompts((_, choices) =>
        {
            if (choices.Contains(ConfigurationStarter.Print))
            {
                destinations = choices;
                return "Cancel";
            }
            return choices[0];
        }, _ => throw new InvalidOperationException(), messages.Add);

        executor.RunWizard(prompts, target.FullName, null).ShouldBe(1);
        destinations.ShouldContain(ConfigurationStarter.Print);
        destinations.Contains(Path.Combine(target.FullName, "GitVersion.yml")).ShouldBe(!configured);
        messages.Any(message => message.Contains(rootFile, StringComparison.Ordinal)).ShouldBe(configured);
    }

    [Test]
    public void WizardRechecksRootConfigurationAfterPreview()
    {
        this.directory.CreateSubdirectory(".git");
        var child = this.directory.CreateSubdirectory("child");
        var rootFile = Path.Combine(this.directory.FullName, "GitVersion.yml");
        using var host = CliHost.CreateCliHostBuilder(["config", "init"]).Build();
        var executor = host.Services.GetRequiredService<ConfigurationWizardExecutor>();
        var prompts = new WizardPrompts((_, choices) =>
        {
            if (choices.Contains("Create"))
            {
                File.WriteAllText(rootFile, "{}");
            }
            return choices[0];
        }, _ => throw new InvalidOperationException(), _ => { });

        var error = Should.Throw<WarningException>(() => executor.RunWizard(prompts, child.FullName, null));

        error.Message.ShouldContain(rootFile);
        child.GetFiles().ShouldBeEmpty();
    }

    [TestCase("GitVersion.yml", "GitVersion.yml")]
    [TestCase("GitVersion.yaml", ".GitVersion.yml")]
    [TestCase(".GitVersion.yml", "GitVersion.yaml")]
    [TestCase(".GitVersion.yaml", ".gitversion.YAML")]
    public void CannotCreateConflictingConfigurationBelowRepositoryRoot(string rootName, string outputName)
    {
        this.directory.CreateSubdirectory(".git");
        var child = this.directory.CreateSubdirectory("src/app");
        var rootFile = Path.Combine(this.directory.FullName, rootName);
        File.WriteAllText(rootFile, "workflow: GitFlow/v1");

        var result = Execute($"config init --workflow GitHubFlow/v1 --output {outputName}", child.FullName);

        result.ExitCode.ShouldBe(1, result.Output);
        result.StandardError!.ShouldContain(rootName);
        result.StandardOutput.ShouldBeEmpty();
        child.GetFiles().ShouldBeEmpty();
        File.ReadAllText(rootFile).ShouldBe("workflow: GitFlow/v1");
        Execute("config validate", child.FullName).ExitCode.ShouldBe(0);
    }

    [Test]
    public void CustomOutputAndStdoutDoNotInterfereWithRootDiscovery()
    {
        this.directory.CreateSubdirectory(".git");
        var child = this.directory.CreateSubdirectory("child");
        File.WriteAllText(Path.Combine(this.directory.FullName, "GitVersion.yml"), "workflow: GitFlow/v1");

        const string command = "config init --workflow GitHubFlow/v1";
        Execute(command, child.FullName).StandardOutput!.TrimEnd().ShouldBe("workflow: GitHubFlow/v1");
        Execute(command + " --output child/candidate.yml").ExitCode.ShouldBe(0);
        File.ReadAllText(Path.Combine(child.FullName, "candidate.yml")).ShouldContain("GitHubFlow/v1");
        Execute(command + " --output child/GitVersion.yml --force").ExitCode.ShouldBe(1);
        child.GetFiles().Length.ShouldBe(1);
        Execute("config validate", child.FullName).ExitCode.ShouldBe(0);
    }

    [Test]
    public void NestedRepositoryUsesItsOwnRoot()
    {
        this.directory.CreateSubdirectory(".git");
        File.WriteAllText(Path.Combine(this.directory.FullName, "GitVersion.yml"), "{}");
        var nested = this.directory.CreateSubdirectory("nested");
        nested.CreateSubdirectory(".git");
        var child = nested.CreateSubdirectory("child");

        var result = Execute("config init --workflow GitFlow/v1 --output GitVersion.yml", child.FullName);

        result.ExitCode.ShouldBe(0, result.Output);
        Execute("config validate", child.FullName).ExitCode.ShouldBe(0);
    }

    [Test]
    public void RequiresForceToReplaceExistingFile()
    {
        var path = Path.Combine(this.directory.FullName, "GitVersion.yml");
        File.WriteAllText(path, "# original");
        const string command = "config init --workflow GitFlow/v1 --output GitVersion.yml";
        Execute(command).ExitCode.ShouldNotBe(0);
        File.ReadAllText(path).ShouldBe("# original");
        Execute(command + " --force").ExitCode.ShouldBe(0);
        File.ReadAllText(path).ShouldBe("workflow: GitFlow/v1\n");
        this.directory.GetFiles().Length.ShouldBe(1);
    }

    [Test]
    public void BackRebuildsPreviewAndRetainsDestination()
    {
        var answers = new Queue<string>(["Quick", "GitFlow/v1", "other.yml", "Back", "Back", "GitHubFlow/v1", "other.yml", "Create"]);
        var previews = new List<string>();
        var result = ConfigurationStarter.RunWizard(new ConfigurationResolver(new ConfigurationSerializer()),
            ["default.yml", "other.yml"], new WizardPrompts((_, choices) =>
            {
                var answer = answers.Dequeue();
                choices.ShouldContain(answer);
                if (answer == "other.yml" && previews.Count > 0)
                {
                    choices[0].ShouldBe(answer);
                }
                return answer;
            }, _ => throw new InvalidOperationException(), text =>
            {
                if (text.StartsWith("Preview", StringComparison.Ordinal))
                {
                    previews.Add(text);
                }
            }));

        previews.ShouldBe(new[] { "Preview (other.yml)\nworkflow: GitFlow/v1\n", "Preview (other.yml)\nworkflow: GitHubFlow/v1\n" });
        result.ShouldBe(new ConfigurationStarter.Candidate("other.yml", "workflow: GitHubFlow/v1\n"));
        answers.ShouldBeEmpty();
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void CancelReturnsNoCandidate(int step)
    {
        var result = ConfigurationStarter.RunWizard(new ConfigurationResolver(new ConfigurationSerializer()),
            ["GitVersion.yml"], new WizardPrompts((_, choices) => step-- == 0 ? "Cancel" : choices[0], _ => "", _ => { }));
        result.ShouldBeNull();
    }

    private ExecutionResults Execute(string command, string? workingDirectory = null) =>
        GitVersionHelper.ExecuteIn(workingDirectory ?? this.directory.FullName, " " + command, false,
            new("GITVERSION_CONFIGURATION_VERSION", "v7"), new("GITVERSION_ARGUMENT_PARSER_VERSION", "v7"));
}
