using GitVersion.Lib;
using GitVersion.Tests;
using LibGit2Sharp;

namespace GitVersion.App.Tests;

[TestFixture]
[NonParallelizable]
public class LibraryParityTests
{
    [Test]
    public async Task LocalHistoryMatchesCli()
    {
        using var fixture = new EmptyRepositoryFixture();
        fixture.MakeATaggedCommit("1.2.3");
        await AssertParity(fixture);

        fixture.BranchTo("feature/local");
        fixture.MakeACommit();
        await AssertParity(fixture);

        fixture.MergeTo("main");
        await AssertParity(fixture);

        Commands.Checkout(fixture.Repository, fixture.Repository.Head.Tip);
        await File.WriteAllTextAsync(Path.Combine(fixture.RepositoryPath, "dirty.txt"), "untracked");
        await AssertParity(fixture);
    }

    [TestCase(null)]
    [TestCase("custom.yml")]
    public async Task ConfigurationMatchesCli(string? config)
    {
        using var fixture = new EmptyRepositoryFixture();
        fixture.MakeACommit();
        await File.WriteAllTextAsync(Path.Combine(fixture.RepositoryPath, config ?? ".GitVersion.yaml"),
            "output:\n  custom-version-format: 'local-{Major}'");
        await AssertParity(fixture, config);
        GitVersionCalculator.Calculate(fixture.RepositoryPath, config).CustomVersion.ShouldStartWith("local-");
    }

    [Test]
    public async Task OptionsMatchCliOverrides()
    {
        using var fixture = new EmptyRepositoryFixture();
        fixture.MakeATaggedCommit("release-3.2.1");
        var cli = await new ProgramFixture(fixture.RepositoryPath).Run(
            "--no-fetch", "--no-cache", "--no-normalize", "--override-config", "calculation.tag-prefix=release-");
        cli.ExitCode.ShouldBe(0, cli.Log);
        var options = new GitVersionOptions
        {
            WorkingDirectory = fixture.RepositoryPath,
            ConfigurationInfo =
            {
                OverrideConfiguration = new Dictionary<object, object?>
                {
                    ["calculation"] = new Dictionary<object, object?> { ["tag-prefix"] = "release-" }
                }
            }
        };
        var actual = GitVersionCalculator.Calculate(options);
        actual.FullSemVer.ShouldBe("3.2.1");
        actual.ToJson().ShouldBe(cli.Output.ShouldNotBeNull().Trim());
    }

    private static async Task AssertParity(EmptyRepositoryFixture fixture, string? config = null)
    {
        var args = new List<string> { "--no-fetch", "--no-cache", "--no-normalize" };
        if (config != null)
        {
            args.AddRange(["--config", config]);
        }

        var cli = await new ProgramFixture(fixture.RepositoryPath).Run(args: [.. args]);
        cli.ExitCode.ShouldBe(0, cli.Log);
        var actual = GitVersionCalculator.Calculate(fixture.RepositoryPath, config);
        // Compare the wire representation. CLI deserialization maps an absent VersionSourceSha to an empty string.
        actual.ToJson().ShouldBe(cli.Output.ShouldNotBeNull().Trim());
    }
}
