using GitVersion.Configuration;

namespace GitVersion.Tests.IntegrationTests;

[TestFixture]
[NonParallelizable]
public class IgnoredBranchPointScenarios : TestBase
{
    [Test]
    public void DetachedHistoricalCheckoutDoesNotCountLaterMainCommits()
    {
        using var fixture = new EmptyRepositoryFixture();
        CommitPaths(fixture, "foo/file");
        fixture.ApplyTag("1.0.0");
        var historicalCommit = CommitPaths(fixture, "foo/file");
        CommitPaths(fixture, "foo/file");
        fixture.Checkout(historicalCommit.Sha);

        var variables = fixture.GetVersion(TrunkBasedConfigurationBuilder.New.Build(), onlyTrackedBranches: false);

        variables.FullSemVer.ShouldBe("1.0.1");
        variables.Sha.ShouldBe(historicalCommit.Sha);
    }

    [Test]
    public void ExplicitTargetUsesTheSameUnreachableRevisionFallbackAsContext()
    {
        using var fixture = new EmptyRepositoryFixture();
        CommitPaths(fixture, "foo/file");
        fixture.ApplyTag("1.0.0");
        fixture.BranchTo("feature/unrelated");
        CommitPaths(fixture, "bar/file");
        fixture.Checkout(MainBranch);
        var requestedCommit = CommitPaths(fixture, "foo/file");
        var tip = CommitPaths(fixture, "foo/file");
        fixture.Checkout("feature/unrelated");

        var variables = fixture.GetVersion(TrunkBasedConfigurationBuilder.New.Build(),
            commitId: requestedCommit.Sha, targetBranch: MainBranch);

        variables.FullSemVer.ShouldBe("1.0.2");
        variables.Sha.ShouldBe(tip.Sha);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void UnresolvedRevisionRetainsIgnoredTipBranchContext(bool ignoreBySha)
    {
        using var fixture = new EmptyRepositoryFixture();
        var configuration = CreateHistory(fixture, ignoreBySha);
        fixture.BranchTo("pull/112/merge");

        fixture.AssertFullSemver("10.20.4-PullRequest112.0", configuration, commitId: new string('0', 40));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void IgnoredTipWithLocalAndRemoteMainDoesNotAddDummyIncrement(bool ignoreBySha)
    {
        using var fixture = new EmptyRepositoryFixture();
        var configuration = CreateHistory(fixture, ignoreBySha);
        fixture.Repository.Refs.Add("refs/remotes/origin/main", fixture.Repository.Head.Tip.Id);
        fixture.BranchTo("pull/115/merge");

        fixture.AssertFullSemver("10.20.4-PullRequest115.0", configuration);
    }

    [TestCase(true, true, "10.21.0-PullRequest113.1")]
    [TestCase(false, true, "10.21.0-PullRequest113.1")]
    [TestCase(true, false, "10.21.0-PullRequest113.0")]
    [TestCase(false, false, "10.21.0-PullRequest113.0")]
    public void PullRequestFromIgnoredOnlyFeatureInheritsMinor(bool ignoreBySha, bool addIncludedWork, string expectedVersion)
    {
        using var fixture = new EmptyRepositoryFixture();
        var configuration = CreateHistory(fixture, ignoreBySha);
        fixture.BranchTo("feature/foo");
        var ignoredCommit = CommitPaths(fixture, "bar/file");
        configuration = WithIgnoredCommit(configuration, ignoredCommit, ignoreBySha);
        fixture.BranchTo("pull/113/merge");
        if (addIncludedWork)
        {
            CommitPaths(fixture, "foo/file");
        }

        fixture.AssertFullSemver(expectedVersion, configuration);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void MergedPullRequestRetainsIgnoredFeatureBranchPoint(bool ignoreBySha)
    {
        using var fixture = new EmptyRepositoryFixture();
        var configuration = CreateHistory(fixture, ignoreBySha);
        fixture.BranchTo("feature/foo");
        var ignoredCommit = CommitPaths(fixture, "bar/file");
        configuration = WithIgnoredCommit(configuration, ignoredCommit, ignoreBySha);
        fixture.BranchTo("pull/114/merge");
        CommitPaths(fixture, "foo/file");
        fixture.Checkout(MainBranch);
        fixture.MergeNoFF("pull/114/merge");

        fixture.AssertFullSemver("10.21.0", configuration);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void MainMergedIntoPullRequestRetainsIgnoredFeatureBranchPoint(bool ignoreBySha)
    {
        using var fixture = new EmptyRepositoryFixture();
        var configuration = CreateHistory(fixture, ignoreBySha);
        fixture.BranchTo("feature/foo");
        var ignoredCommit = CommitPaths(fixture, "bar/file");
        configuration = WithIgnoredCommit(configuration, ignoredCommit, ignoreBySha);
        fixture.BranchTo("pull/116/merge");
        CommitPaths(fixture, "foo/pr");
        fixture.Checkout(MainBranch);
        var mainCommit = CommitPaths(fixture, "foo/main");
        fixture.Checkout("pull/116/merge");
        fixture.MergeNoFF(MainBranch);

        var variables = fixture.GetVersion(configuration);

        // The latest main commit is the source; only the PR commit and merge remain in the suffix.
        variables.VersionSourceSha.ShouldBe(mainCommit.Sha);
        variables.FullSemVer.ShouldBe("10.21.0-PullRequest116.2");
    }

    [TestCase(true, "major", "patch", "2.0.0-foo.1")]
    [TestCase(false, "major", "patch", "2.0.0-foo.1")]
    [TestCase(true, "patch", "major", "1.1.0-foo.1")]
    [TestCase(false, "patch", "major", "1.1.0-foo.1")]
    public void IgnoredTipPreservesIncludedBumpAndExcludesIgnoredMessageAndTag(
        bool ignoreBySha, string includedBump, string ignoredBump, string expectedVersion)
    {
        using var fixture = new EmptyRepositoryFixture();
        CommitPaths(fixture, "foo/file", "bar/file");
        fixture.ApplyTag("1.0.0");
        fixture.BranchTo("feature/foo");
        var includedCommit = CommitPathsWithMessage(fixture, "+semver: " + includedBump, "foo/file");
        var ignoredCommit = CommitPathsWithMessage(fixture, "+semver: " + ignoredBump, "bar/file");
        fixture.ApplyTag("99.0.0");
        var configuration = WithIgnoredCommit(TrunkBasedConfigurationBuilder.New.WithIgnoreConfiguration(
            new IgnoreConfiguration { Paths = ignoreBySha ? [] : ["^(?!foo/).*"] }).Build(), ignoredCommit, ignoreBySha);

        var variables = fixture.GetVersion(configuration);

        variables.FullSemVer.ShouldBe(expectedVersion);
        variables.Sha.ShouldBe(includedCommit.Sha);
    }

    [TestCase(true, "feature/foo", "10.21.0-foo.0")]
    [TestCase(false, "feature/foo", "10.21.0-foo.0")]
    [TestCase(true, "pull/110/merge", "10.21.0-PullRequest110.0")]
    [TestCase(false, "pull/110/merge", "10.21.0-PullRequest110.0")]
    public void TrunkBasedBranchAtIgnoredTipPreservesSourceContext(bool ignoreBySha, string branch, string expectedVersion)
    {
        using var fixture = new EmptyRepositoryFixture();
        var configuration = CreateHistory(fixture, ignoreBySha);
        fixture.AssertFullSemver("10.20.3", configuration);

        fixture.BranchTo("feature/foo");
        if (branch != "feature/foo")
        {
            fixture.BranchTo(branch);
        }

        fixture.AssertFullSemver(expectedVersion, configuration);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void TrunkBasedMergeAfterIgnoredTipCountsOnlyFeatureWork(bool ignoreBySha)
    {
        using var fixture = new EmptyRepositoryFixture();
        var configuration = CreateHistory(fixture, ignoreBySha);
        fixture.BranchTo("feature/foo");
        CommitPaths(fixture, "foo/file");
        CommitPaths(fixture, "foo/file");
        fixture.AssertFullSemver("10.21.0-foo.2", configuration);
        fixture.Checkout(MainBranch);
        fixture.BranchTo("pull/111/merge");
        fixture.MergeNoFF("feature/foo");

        fixture.AssertFullSemver("10.21.0-PullRequest111.3", configuration);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void TrunkBasedHistoricalCommitExcludesLaterFeatureWork(bool ignoreBySha)
    {
        using var fixture = new EmptyRepositoryFixture();
        var configuration = CreateHistory(fixture, ignoreBySha);
        var branchPoint = fixture.Repository.Head.Tip;
        fixture.BranchTo("feature/foo");
        var firstFeatureCommit = CommitPaths(fixture, "foo/file");
        CommitPaths(fixture, "foo/file");

        fixture.AssertFullSemver("10.21.0-foo.1", configuration, commitId: firstFeatureCommit.Sha);
        fixture.AssertFullSemver("10.21.0-foo.0", configuration, commitId: branchPoint.Sha);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void TrunkBasedUnreachableCommitPreservesCurrentBranchFallback(bool ignoreBySha)
    {
        using var fixture = new EmptyRepositoryFixture();
        var configuration = CreateHistory(fixture, ignoreBySha);
        fixture.BranchTo("feature/foo");
        CommitPaths(fixture, "foo/file");
        fixture.Checkout(MainBranch);
        fixture.BranchTo("feature/unrelated");
        var otherCommit = CommitPaths(fixture, "bar/file");
        fixture.Checkout("feature/foo");
        CommitPaths(fixture, "foo/file");

        // A revision not reachable from HEAD retains the existing fallback to the current branch's latest commit.
        fixture.AssertFullSemver("10.21.0-foo.2", configuration, commitId: otherCommit.Sha);
    }

    private static IGitVersionConfiguration WithIgnoredCommit(IGitVersionConfiguration configuration,
        LibGit2Sharp.Commit commit, bool ignoreBySha)
        => TrunkBasedConfigurationBuilder.New.WithIgnoreConfiguration(new IgnoreConfiguration
        {
            Shas = ignoreBySha ? [.. configuration.Ignore.Shas, commit.Sha] : [],
            Paths = [.. configuration.Ignore.Paths]
        }).Build();

    private static IGitVersionConfiguration CreateHistory(EmptyRepositoryFixture fixture, bool ignoreBySha)
    {
        CommitPaths(fixture, "foo/file", "bar/file");
        fixture.ApplyTag("10.20.0");
        CommitPaths(fixture, "foo/file");
        var firstBar = CommitPaths(fixture, "bar/file");
        CommitPaths(fixture, "foo/file");
        CommitPaths(fixture, "foo/file");
        var lastBar = CommitPaths(fixture, "bar/file");
        var ignore = ignoreBySha
            ? new IgnoreConfiguration { Shas = [firstBar.Sha, lastBar.Sha] }
            : new IgnoreConfiguration { Paths = ["^(?!foo/).*"] };

        fixture.AssertFullSemver("10.20.5", TrunkBasedConfigurationBuilder.New.Build());
        return TrunkBasedConfigurationBuilder.New.WithIgnoreConfiguration(ignore).Build();
    }

    private static LibGit2Sharp.Commit CommitPaths(EmptyRepositoryFixture fixture, params string[] paths)
        => CommitPathsWithMessage(fixture, "Change " + string.Join(", ", paths), paths);

    private static LibGit2Sharp.Commit CommitPathsWithMessage(EmptyRepositoryFixture fixture, string message, params string[] paths)
    {
        foreach (var path in paths)
        {
            var file = Path.Combine(fixture.RepositoryPath, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.AppendAllText(file, "Change\n");
        }
        LibGit2Sharp.Commands.Stage(fixture.Repository, "*");
        var signature = Generate.SignatureNow();
        return fixture.Repository.Commit(message, signature, signature, new LibGit2Sharp.CommitOptions());
    }
}
