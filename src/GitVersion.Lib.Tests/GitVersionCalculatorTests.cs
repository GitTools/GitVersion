namespace GitVersion.Lib.Tests;

[TestFixture]
public class GitVersionCalculatorTests
{
    [Test]
    public void TaggedHead()
    {
        using var fixture = new EmptyRepositoryFixture();
        var sha = fixture.MakeATaggedCommit("1.2.3");
        var result = GitVersionCalculator.Calculate(fixture.RepositoryPath);
        result.FullSemVer.ShouldBe("1.2.3");
        result.Sha.ShouldBe(sha);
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
    public void RejectsShallowHistory()
    {
        using var fixture = new EmptyRepositoryFixture();
        var sha = fixture.MakeACommit();
        File.WriteAllText(Path.Combine(fixture.Repository.Info.Path, "shallow"), sha + "\n");
        Should.Throw<InvalidOperationException>(() => GitVersionCalculator.Calculate(fixture.RepositoryPath))
            .Message.ShouldContain("shallow");
    }

    [Test]
    public void RejectsMissingHistoryWithoutFetching()
    {
        using var fixture = new EmptyRepositoryFixture();
        var parent = fixture.MakeACommit();
        fixture.MakeACommit();
        var file = Path.Combine(fixture.Repository.Info.Path, "objects", parent[..2], parent[2..]);
        File.Move(file, file + ".missing");
        Should.Throw<GitVersionException>(() => GitVersionCalculator.Calculate(fixture.RepositoryPath));
        File.Exists(file).ShouldBeFalse();
    }

    [Test]
    public void RejectsEmptyRepository()
    {
        using var fixture = new EmptyRepositoryFixture();
        Should.Throw<GitVersionException>(() => GitVersionCalculator.Calculate(fixture.RepositoryPath));
    }
}
