using GitVersion.OutputVariables;

namespace GitVersion.Lib.Tests;

[TestFixture]
public class GitVersionCalculatorTests
{
    [Test]
    public void TaggedHead()
    {
        using var fixture = new EmptyRepositoryFixture();
        var sha = fixture.MakeATaggedCommit("1.2.3");
        Func<string, GitVersionVariables> calculate = GitVersionCalculator.Calculate;
        var result = calculate(fixture.RepositoryPath);
        result.FullSemVer.ShouldBe("1.2.3");
        result.Sha.ShouldBe(sha);
    }

    [Test]
    public void IgnoredTipReportsTheCalculationCommitAndCurrentWorkingTreeStatus()
    {
        using var fixture = new EmptyRepositoryFixture();
        var parent = fixture.MakeATaggedCommit("1.2.3");
        var tip = fixture.MakeACommit();
        File.WriteAllText(Path.Combine(fixture.RepositoryPath, "GitVersion.yml"),
            $"calculation:\n  ignore:\n    sha: [{tip}]");

        var result = GitVersionCalculator.Calculate(fixture.RepositoryPath);

        result.Sha.ShouldBe(parent);
        result.UncommittedChanges.ShouldBe("1");
        fixture.Repository.Head.Tip.Sha.ShouldBe(tip);
    }

    [Test]
    public void OptionsOverrideTheSelectedFileForOneCalculation()
    {
        using var fixture = new EmptyRepositoryFixture();
        fixture.MakeATaggedCommit("1.2.3");
        var root = fixture.RepositoryPath;
        File.WriteAllText(Path.Combine(root, "custom.yml"), "output:\n  custom-version-format: 'file-{Major}'");
        var overrides = new Dictionary<object, object?>
        {
            ["output"] = new Dictionary<object, object?> { ["custom-version-format"] = "runtime-{Major}" }
        };
        var options = new GitVersionOptions
        {
            WorkingDirectory = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName,
            ConfigurationInfo = { ConfigurationFile = "custom.yml", OverrideConfiguration = overrides },
            OutputFile = Path.Combine(root, "output.json"),
            LogFilePath = Path.Combine(root, "log.txt")
        };
        var before = Snapshot(root);
        GitVersionCalculator.Calculate(options).CustomVersion.ShouldBe("runtime-1");
        GitVersionCalculator.Calculate(root, "custom.yml").CustomVersion.ShouldBe("file-1");
        GitVersionCalculator.Calculate(root, null).ShouldBe(GitVersionCalculator.Calculate(root));
        options.WorkingDirectory.ShouldBe(Path.Combine(root, "nested"));
        options.ConfigurationInfo.ConfigurationFile.ShouldBe("custom.yml");
        options.ConfigurationInfo.OverrideConfiguration.ShouldBeSameAs(overrides);
        options.Settings.NoCache.ShouldBeFalse();
        options.Settings.NoFetch.ShouldBeFalse();
        options.Settings.NoNormalize.ShouldBeFalse();
        Snapshot(root).ShouldBe(before);
    }

    [Test]
    public void RejectsUnsupportedTargetsBeforeRepositoryDiscovery()
    {
        foreach (var target in new GitVersionOptions[]
                 {
                     new() { RepositoryInfo = { TargetUrl = "https://example.invalid/repo" } },
                     new() { RepositoryInfo = { ClonePath = "clone" } },
                     new() { RepositoryInfo = { TargetBranch = "develop" } },
                     new() { RepositoryInfo = { CommitId = "abc123" } }
                 })
        {
            Should.Throw<ArgumentException>(() => GitVersionCalculator.Calculate(target)).Message.ShouldContain("local HEAD");
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TrackedBranchFilterAppliesToDetachedHead(bool advanceMain)
    {
        using var fixture = new EmptyRepositoryFixture();
        var sha = fixture.MakeATaggedCommit("1.2.3");
        if (advanceMain)
        {
            fixture.MakeACommit();
        }

        fixture.Checkout(sha);
        var options = new GitVersionOptions
        {
            WorkingDirectory = fixture.RepositoryPath,
            Settings = { OnlyTrackedBranches = true }
        };
        GitVersionCalculator.Calculate(fixture.RepositoryPath).BranchName.ShouldBe("main");
        var result = GitVersionCalculator.Calculate(options);
        result.BranchName.ShouldBe("(no branch)");
        result.Sha.ShouldBe(sha);
        fixture.Repository.Info.IsHeadDetached.ShouldBeTrue();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void UntrackedTipCannotDisplaceTrackedBranchOnDetachedHead(bool advanceMain)
    {
        using var fixture = new EmptyRepositoryFixture();
        var sha = fixture.MakeACommit();
        var repository = fixture.Repository;
        if (advanceMain)
        {
            fixture.MakeACommit();
        }

        repository.Network.Remotes.Add("origin", "https://example.invalid/repo");
        repository.Refs.Add("refs/remotes/origin/main", repository.Head.Tip.Id);
        repository.Config.Set("branch.main.remote", "origin");
        repository.Config.Set("branch.main.merge", "refs/heads/main");
        fixture.Checkout(sha);
        var options = new GitVersionOptions
        {
            WorkingDirectory = fixture.RepositoryPath,
            Settings = { OnlyTrackedBranches = true }
        };

        var before = GitVersionCalculator.Calculate(options);
        before.BranchName.ShouldBe(advanceMain ? "main" : "origin/main");
        fixture.CreateBranch("feature/untracked");
        var after = GitVersionCalculator.Calculate(options);
        after.BranchName.ShouldBe(before.BranchName);
        after.FullSemVer.ShouldBe(before.FullSemVer);
        after.Sha.ShouldBe(sha);
        repository.Info.IsHeadDetached.ShouldBeTrue();
    }

    [Test]
    public async Task IndependentCallsSeeCurrentHead()
    {
        using var first = new EmptyRepositoryFixture();
        using var second = new EmptyRepositoryFixture();
        first.MakeATaggedCommit("1.0.0");
        second.MakeATaggedCommit("2.0.0");

        var results = await Task.WhenAll(new[] { first, second }.Select(fixture =>
            Task.Run(() => GitVersionCalculator.Calculate(fixture.RepositoryPath))));
        results.Select(result => result.FullSemVer).ShouldBe(["1.0.0", "2.0.0"]);

        var sha = first.MakeACommit();
        GitVersionCalculator.Calculate(first.RepositoryPath).Sha.ShouldBe(sha);
    }

    [Test]
    [NonParallelizable]
    public void LeavesRepositoryAndHostUnchanged()
    {
        using var fixture = new EmptyRepositoryFixture();
        fixture.MakeATaggedCommit("1.2.3");
        var root = fixture.RepositoryPath;
        var subdirectory = Directory.CreateDirectory(Path.Combine(root, "nested"));
        File.WriteAllText(Path.Combine(root, "custom.yml"), "output:\n  custom-version-format: '{env:GIT_BRANCH}'");
        var before = Snapshot(root);
        var cwd = SysEnv.CurrentDirectory;
        var logger = Serilog.Log.Logger;
        var stdout = Console.Out;
        var stderr = Console.Error;
        using var captured = new StringWriter();
        var branch = SysEnv.GetEnvironmentVariable("GIT_BRANCH");
        var path = SysEnv.GetEnvironmentVariable("PATH");
        try
        {
            SysEnv.SetEnvironmentVariable("GIT_BRANCH", "feature/host");
            SysEnv.SetEnvironmentVariable("PATH", subdirectory.FullName);
            Console.SetOut(captured);
            Console.SetError(captured);
            var result = GitVersionCalculator.Calculate(subdirectory.FullName, "custom.yml");
            result.BranchName.ShouldBe("main");
            result.CustomVersion.ShouldBe("feature-host");
            result.UncommittedChanges.ShouldBe("1");
            SysEnv.GetEnvironmentVariable("GIT_BRANCH").ShouldBe("feature/host");
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            SysEnv.SetEnvironmentVariable("PATH", path);
            SysEnv.SetEnvironmentVariable("GIT_BRANCH", branch);
        }

        captured.ToString().ShouldBeEmpty();
        SysEnv.CurrentDirectory.ShouldBe(cwd);
        Serilog.Log.Logger.ShouldBeSameAs(logger);
        Snapshot(root).ShouldBe(before);
    }

    private static string[] Snapshot(string root) =>
        [.. Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path => Directory.Exists(path) ? path : path + ":" + Convert.ToBase64String(File.ReadAllBytes(path)))];

    [Test]
    public void RejectsMissingNonRepositoryAndBareDirectories()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            Should.Throw<DirectoryNotFoundException>(() => GitVersionCalculator.Calculate(Path.Combine(directory.FullName, "missing")));
            Should.Throw<ArgumentException>(() => GitVersionCalculator.Calculate(directory.FullName));
            LibGit2Sharp.Repository.Init(directory.FullName, isBare: true);
            Should.Throw<ArgumentException>(() => GitVersionCalculator.Calculate(directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public void ReportsConfigurationFailuresAndCanRetry()
    {
        using var fixture = new EmptyRepositoryFixture();
        fixture.MakeATaggedCommit("1.2.3");
        var config = Path.Combine(fixture.RepositoryPath, "custom.yml");
        File.WriteAllText(Path.Combine(fixture.RepositoryPath, "GitVersion.yml"), "workflow: GitFlow/v1");
        var missing = Should.Throw<FileNotFoundException>(() => GitVersionCalculator.Calculate(fixture.RepositoryPath, config));
        missing.FileName.ShouldBe(config);
        File.WriteAllText(config, "invalid-setting: true");
        Should.Throw<GitVersionException>(() => GitVersionCalculator.Calculate(fixture.RepositoryPath, config));
        AssertReleased(config);
        File.WriteAllText(config, "workflow: GitHubFlow/v1");
        GitVersionCalculator.Calculate(fixture.RepositoryPath, config).FullSemVer.ShouldBe("1.2.3");
        AssertReleased(config);
    }

    private static void AssertReleased(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        stream.CanRead.ShouldBeTrue();
    }

    [Test]
    public void ShallowHistoryRequiresExplicitOptIn()
    {
        using var fixture = new EmptyRepositoryFixture();
        var parent = fixture.MakeACommit();
        var sha = fixture.MakeACommit();
        HideCommitObject(fixture, parent);
        File.WriteAllText(Path.Combine(fixture.Repository.Info.Path, "shallow"), sha + "\n");
        Should.Throw<InvalidOperationException>(() => GitVersionCalculator.Calculate(fixture.RepositoryPath))
            .Message.ShouldContain("shallow");
        var options = new GitVersionOptions
        {
            WorkingDirectory = fixture.RepositoryPath,
            Settings = { AllowShallow = true }
        };
        GitVersionCalculator.Calculate(options).Sha.ShouldBe(sha);
    }

    [Test]
    public void RejectsMissingHistoryWithoutFetching()
    {
        using var fixture = new EmptyRepositoryFixture();
        var parent = fixture.MakeACommit();
        fixture.MakeACommit();
        var file = HideCommitObject(fixture, parent);
        Should.Throw<GitVersionException>(() => GitVersionCalculator.Calculate(fixture.RepositoryPath));
        File.Exists(file).ShouldBeFalse();
    }

    private static string HideCommitObject(EmptyRepositoryFixture fixture, string sha)
    {
        var file = Path.Combine(fixture.Repository.Info.Path, "objects", sha[..2], sha[2..]);
        File.Move(file, file + ".missing");
        return file;
    }

    [Test]
    public void RejectsEmptyRepository()
    {
        using var fixture = new EmptyRepositoryFixture();
        Should.Throw<GitVersionException>(() => GitVersionCalculator.Calculate(fixture.RepositoryPath));
    }
}
