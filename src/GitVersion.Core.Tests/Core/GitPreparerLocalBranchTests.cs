using GitVersion.Agents;
using GitVersion.Extensions;
using GitVersion.Git;
using GitVersion.Helpers;
using GitVersion.Testing.Extensions;
using LibGit2Sharp;

namespace GitVersion.Tests;

[TestFixture]
public class GitPreparerLocalBranchTests : TestBase
{
    [Test]
    public void NumberOfGitProcessesDoesNotDependOnTheNumberOfRemoteBranches()
    {
        using var few = CreateFixture("feature/1", "feature/2");
        using var many = CreateFixture([.. Enumerable.Range(1, 12).Select(index => $"feature/{index}")]);

        var fewCommands = Prepare(few);
        var manyCommands = Prepare(many);

        many.LocalRepositoryFixture.Repository.Branches.Count(branch => !branch.IsRemote).ShouldBe(13);
        manyCommands.Count.ShouldBe(fewCommands.Count, string.Join(SysEnv.NewLine, manyCommands));
    }

    [Test]
    public void CreatesTrackedBranchesForNamesThatNeedQuoting()
    {
        string[] names = ["feature/a/b", "fix#12", "semi;colon", "br]acket", "grüße/世界", "a.b"];
        using var fixture = CreateFixture(names);
        var configPath = ConfigPath(fixture);
        FileSystemHelper.File.WriteAllText(configPath, FileSystemHelper.File.ReadAllText(configPath).TrimEnd());

        Prepare(fixture);

        using var repository = new Repository(fixture.LocalRepositoryFixture.RepositoryPath);
        foreach (var name in names)
        {
            var branch = repository.Branches[$"refs/heads/{name}"].ShouldNotBeNull(name);
            branch.Tip.Sha.ShouldBe(repository.Branches[$"refs/remotes/origin/{name}"].Tip.Sha);
            repository.Config.Get<string>(["branch", name, "remote"]).Value.ShouldBe("origin");
            repository.Config.Get<string>(["branch", name, "merge"]).Value.ShouldBe($"refs/heads/{name}");
        }
        FileSystemHelper.File.Exists(configPath + ".lock").ShouldBeFalse();
        Prepare(fixture).ShouldNotContain(command => command.StartsWith("update-ref") || command.StartsWith("config"));
    }

    [Test]
    public void UsesANameThatIsAWholeReferenceAsThatReference()
    {
        using var fixture = CreateFixture("a", "b", "refs/heads/topic", "refs/tags/v2");
        var tip = fixture.LocalRepositoryFixture.Repository.Branches["origin/a"].Tip;

        Prepare(fixture);

        using var prepared = new Repository(fixture.LocalRepositoryFixture.RepositoryPath);
        prepared.Branches["refs/heads/topic"].Tip.Sha.ShouldBe(tip.Sha);
        prepared.Tags["v2"].Target.Sha.ShouldBe(tip.Sha);
        prepared.Config.GetValueOrDefault<string>("branch.topic.merge").ShouldBe("refs/heads/refs/heads/topic");
        prepared.Config.ShouldNotContain(entry => entry.Key.StartsWith("branch.refs/") || entry.Key.StartsWith("branch.v2."));
    }

    [Test]
    public void UpdatesExistingBranchesAndReplacesLeftoverConfiguration()
    {
        using var fixture = CreateFixture("behind", "leftover", "same");
        var repository = fixture.LocalRepositoryFixture.Repository;
        var remoteTip = repository.Branches["origin/behind"].Tip;
        repository.CreateBranch("behind", remoteTip.Parents.Single());
        repository.CreateBranch("same", remoteTip);
        repository.Config.Set("branch.leftover.remote", "other");
        repository.Config.Set("branch.leftover.merge", "refs/heads/other");

        Prepare(fixture);

        using var prepared = new Repository(fixture.LocalRepositoryFixture.RepositoryPath);
        prepared.Branches["behind"].Tip.Sha.ShouldBe(remoteTip.Sha);
        prepared.Branches["behind"].IsTracking.ShouldBeFalse();
        prepared.Branches["same"].IsTracking.ShouldBeFalse();
        prepared.Branches["leftover"].TrackedBranch.CanonicalName.ShouldBe("refs/remotes/origin/leftover");
        prepared.Config.Count(entry => entry.Key == "branch.leftover.merge").ShouldBe(1);
    }

    [TestCase("[branch \"a\"] merge = refs/heads/other\n")]
    [TestCase("[branch.a]\n\tmerge = refs/heads/other\n")]
    [TestCase("[branch\t\"a\"]\n\tmerge = refs/heads/other\n")]
    public void ReplacesLeftoverConfigurationInEveryNotationOfGit(string section)
    {
        using var fixture = CreateFixture("a", "b");
        var configPath = ConfigPath(fixture);
        FileSystemHelper.File.WriteAllText(configPath, FileSystemHelper.File.ReadAllText(configPath) + section);

        Prepare(fixture);

        using var prepared = new Repository(fixture.LocalRepositoryFixture.RepositoryPath);
        prepared.Config.Where(entry => entry.Key == "branch.a.merge").Select(entry => entry.Value).ShouldBe(["refs/heads/a"]);
    }

    [TestCase("\\")]
    [TestCase("\\\n")]
    [TestCase("\\\r\n")]
    public void DoesNotContinueTheLastLineOfTheConfiguration(string ending)
    {
        using var fixture = CreateFixture("a", "b");
        var configPath = ConfigPath(fixture);
        FileSystemHelper.File.WriteAllText(configPath, FileSystemHelper.File.ReadAllText(configPath) + "[branch \"other\"]\n\tdescription = text" + ending);

        Prepare(fixture);

        // LibGit2Sharp continues the line even after an empty one, so git reads the result.
        var result = new GitCliExecutor(NullLogger<GitCliExecutor>.Instance)
            .Execute(fixture.LocalRepositoryFixture.RepositoryPath, ["config", "--local", "--get-regexp", @"^branch\.(a|b|other)\."]);
        result.StandardOutput.Split(SysEnv.NewLine, StringSplitOptions.RemoveEmptyEntries).ShouldBe(
        [
            "branch.other.description text",
            "branch.a.remote origin", "branch.a.merge refs/heads/a",
            "branch.b.remote origin", "branch.b.merge refs/heads/b"
        ], ignoreOrder: true);
    }

    [Test]
    public void DoesNotHoldTheConfigurationLockWhileGitRuns()
    {
        using var fixture = CreateFixture("a", "b");
        var lockPath = ConfigPath(fixture) + ".lock";

        Prepare(fixture, () => FileSystemHelper.File.Exists(lockPath).ShouldBeFalse());
    }

    [Test]
    public void LeavesTheConfigurationAloneWhenNoBranchIsNew()
    {
        using var fixture = CreateFixture("a", "b");
        var repository = fixture.LocalRepositoryFixture.Repository;
        var tip = repository.Branches["origin/a"].Tip;
        repository.CreateBranch("a", tip.Parents.Single());
        repository.CreateBranch("b", tip.Parents.Single());
        FileSystemHelper.File.WriteAllText(ConfigPath(fixture) + ".lock", "held");

        Prepare(fixture).Count(command => command.StartsWith("update-ref --stdin")).ShouldBe(1);

        using var prepared = new Repository(fixture.LocalRepositoryFixture.RepositoryPath);
        prepared.Branches["a"].Tip.Sha.ShouldBe(tip.Sha);
        prepared.Branches["b"].Tip.Sha.ShouldBe(tip.Sha);
    }

    [Test]
    public void ReadsTheOutputWhileItWritesTheInput()
    {
        using var fixture = CreateFixture("a");
        const int count = 5000;
        var line = fixture.LocalRepositoryFixture.Repository.Head.Tip.Sha + "\n";
        var executor = new GitCliExecutor(NullLogger<GitCliExecutor>.Instance);

        var execution = Task.Run(() => executor.Execute(fixture.LocalRepositoryFixture.RepositoryPath, ["cat-file", "--batch-check"],
            string.Concat(Enumerable.Repeat(line, count))));

        execution.Wait(TimeSpan.FromSeconds(60)).ShouldBeTrue();
        execution.Result.StandardOutput.Count(character => character == '\n').ShouldBe(count);
    }

    [Test]
    public void ReportsTheErrorOfGitWhenItEndsBeforeItReadsTheInput()
    {
        using var fixture = CreateFixture("a");
        var executor = new GitCliExecutor(NullLogger<GitCliExecutor>.Instance);

        var result = executor.Execute(fixture.LocalRepositoryFixture.RepositoryPath, ["update-ref", "--stdin"], "invalid\n" + new string('x', 1_000_000));

        result.ExitCode.ShouldNotBe(0);
        result.StandardError.ShouldContain("fatal:");
    }

    [Test]
    public void UpdatesTheTargetOfASymbolicBranchLast()
    {
        using var fixture = CreateFixture("alias", "b", "target");
        var repository = fixture.LocalRepositoryFixture.Repository;
        var tip = repository.Branches["origin/target"].Tip;
        repository.Refs.UpdateTarget(repository.Refs["refs/remotes/origin/alias"], tip.Parents.Single().Id);
        repository.CreateBranch("target", tip);
        repository.Refs.Add("refs/heads/alias", "refs/heads/target");

        Prepare(fixture);

        using var prepared = new Repository(fixture.LocalRepositoryFixture.RepositoryPath);
        prepared.Branches["target"].Tip.Sha.ShouldBe(tip.Sha);
        prepared.Branches["b"].Tip.Sha.ShouldBe(tip.Sha);
    }

    [Test]
    public void StopsAtTheFirstBranchThatCannotBeCreated()
    {
        using var fixture = CreateFixture("a", "m/conflict", "z");
        var repository = fixture.LocalRepositoryFixture.Repository;
        repository.CreateBranch("m", repository.Branches["origin/a"].Tip);

        Should.Throw<LockedFileException>(() => Prepare(fixture)).Message.ShouldContain("refs/heads/m/conflict");

        using var prepared = new Repository(fixture.LocalRepositoryFixture.RepositoryPath);
        prepared.Branches["a"].TrackedBranch.CanonicalName.ShouldBe("refs/remotes/origin/a");
        prepared.Branches["z"].ShouldBeNull();
        prepared.Config.ShouldNotContain(entry => entry.Key.StartsWith("branch.z."));
        FileSystemHelper.File.Exists(ConfigPath(fixture) + ".lock").ShouldBeFalse();
    }

    [Test]
    public void TracksTheBranchesThatWereNotCreatedWhileTheConfigurationWasLocked()
    {
        using var fixture = CreateFixture("a", "b", "c");
        var lockPath = ConfigPath(fixture) + ".lock";

        Should.Throw<LockedFileException>(() => Prepare(fixture, () => FileSystemHelper.File.WriteAllText(lockPath, "held")));
        FileSystemHelper.File.Delete(lockPath);
        Prepare(fixture);

        using var prepared = new Repository(fixture.LocalRepositoryFixture.RepositoryPath);
        // Updating one by one creates the first branch before it reaches the lock, and the next run skips it.
        prepared.Branches["a"].IsTracking.ShouldBeFalse();
        prepared.Branches["b"].TrackedBranch.CanonicalName.ShouldBe("refs/remotes/origin/b");
        prepared.Branches["c"].TrackedBranch.CanonicalName.ShouldBe("refs/remotes/origin/c");
    }

    [Test]
    public void LeavesALockedConfigurationAlone()
    {
        using var fixture = CreateFixture("a", "b");
        var configPath = ConfigPath(fixture);
        var original = FileSystemHelper.File.ReadAllText(configPath);
        FileSystemHelper.File.WriteAllText(configPath + ".lock", "held");

        Should.Throw<LockedFileException>(() => Prepare(fixture));

        FileSystemHelper.File.ReadAllText(configPath).ShouldBe(original);
        FileSystemHelper.File.ReadAllText(configPath + ".lock").ShouldBe("held");
        using var prepared = new Repository(fixture.LocalRepositoryFixture.RepositoryPath);
        prepared.Branches["b"].ShouldBeNull();
    }

    private static string ConfigPath(RemoteRepositoryFixture fixture) =>
        FileSystemHelper.Path.Combine(fixture.LocalRepositoryFixture.RepositoryPath, ".git", "config");

    private static RemoteRepositoryFixture CreateFixture(params string[] branchNames) => new(path =>
    {
        Repository.Init(path);
        var repository = new Repository(path);
        repository.MakeCommits(2);
        foreach (var branchName in branchNames)
        {
            repository.CreateBranch(branchName);
        }
        return repository;
    });

    private static List<string> Prepare(RemoteRepositoryFixture fixture, Action? beforeCommand = null)
    {
        var options = Options.Create(new GitVersionOptions
        {
            WorkingDirectory = fixture.LocalRepositoryFixture.RepositoryPath,
            Settings = { NoFetch = true }
        });
        var environment = new TestEnvironment();
        environment.SetEnvironmentVariable(AzurePipelines.EnvironmentVariableName, "true");
        var executor = new RecordingGitCliExecutor(beforeCommand);
        var sp = ConfigureServices(services =>
        {
            services.AddModule(new GitVersionManagedGitModule());
            services.AddSingleton<IGitCliExecutor>(executor);
            services.AddSingleton(options);
            services.AddSingleton<IEnvironment>(environment);
        });
        sp.DiscoverRepository();

        sp.GetRequiredService<IGitPreparer>().Prepare();
        return executor.Commands;
    }

    private sealed class RecordingGitCliExecutor(Action? beforeCommand) : IGitCliExecutor
    {
        private readonly GitCliExecutor inner = new(NullLogger<GitCliExecutor>.Instance);

        public List<string> Commands { get; } = [];

        public GitCliResult Execute(string? workingDirectory, IReadOnlyList<string> arguments, string? standardInput = null)
        {
            beforeCommand?.Invoke();
            Commands.Add(string.Join(' ', arguments));
            return this.inner.Execute(workingDirectory, arguments, standardInput);
        }
    }
}
