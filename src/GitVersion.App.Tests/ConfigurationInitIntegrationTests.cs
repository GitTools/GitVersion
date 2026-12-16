using GitVersion.Configuration;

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

    private ExecutionResults Execute(string command) =>
        GitVersionHelper.ExecuteIn(this.directory.FullName, " " + command, false,
            new("GITVERSION_CONFIGURATION_VERSION", "v7"), new("GITVERSION_ARGUMENT_PARSER_VERSION", "v7"));
}
