using GitVersion.Configuration;

namespace GitVersion.Tests.IntegrationTests;

[TestFixture]
public class IgnoredBranchPointScenarios : TestBase
{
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
    {
        foreach (var path in paths)
        {
            var file = Path.Combine(fixture.RepositoryPath, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.AppendAllText(file, "Change\n");
        }
        LibGit2Sharp.Commands.Stage(fixture.Repository, "*");
        var signature = Generate.SignatureNow();
        return fixture.Repository.Commit("Change " + string.Join(", ", paths), signature, signature, new LibGit2Sharp.CommitOptions());
    }
}
