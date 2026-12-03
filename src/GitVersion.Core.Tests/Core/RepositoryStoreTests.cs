using GitVersion.Configuration;
using GitVersion.Git;

namespace GitVersion.Tests;

[TestFixture]
public class RepositoryStoreTests : TestBase
{
    private readonly ILogger<RepositoryStore> logger;

    public RepositoryStoreTests()
    {
        var sp = ConfigureServices();
        this.logger = sp.GetRequiredService<ILogger<RepositoryStore>>();
    }

    [Test]
    public void FindsCorrectMergeBaseForForwardMerge()
    {
        //*9dfb8b4 49 minutes ago(develop)
        //*54f21b2 53 minutes ago
        //    |\
        //    | | *a219831 51 minutes ago(HEAD -> release-2.0.0)
        //    | |/
        //    | *4441531 54 minutes ago
        //    | *89840df 56 minutes ago
        //    |/
        //*91bf945 58 minutes ago(main)
        using var fixture = new EmptyRepositoryFixture();
        fixture.MakeACommit("initial");
        fixture.BranchTo("develop");
        var expectedReleaseMergeBase = fixture.Repository.Head.Tip.Sha;

        // Create release from develop
        fixture.BranchTo("release-2.0.0");

        // Make some commits on release
        fixture.MakeACommit("release 1");
        fixture.MakeACommit("release 2");
        var expectedDevelopMergeBase = fixture.Repository.Head.Tip.Sha;

        // First forward merge release to develop
        fixture.Checkout("develop");
        fixture.MergeNoFF("release-2.0.0");

        // Make some new commit on release
        fixture.Checkout("release-2.0.0");
        fixture.MakeACommit("release 3 - after first merge");

        // Make new commit on develop
        fixture.Checkout("develop");

        // Checkout to release (no new commits)
        fixture.Checkout("release-2.0.0");

        using var fixtureRepository = fixture.Repository.ToGitRepository();
        var develop = fixtureRepository.FindBranch("develop");
        var release = fixtureRepository.FindBranch("release-2.0.0");
        var gitRepoMetadataProvider = new RepositoryStore(this.logger, fixtureRepository);

        var releaseBranchMergeBase = gitRepoMetadataProvider.FindMergeBase(release, develop);

        var developMergeBase = gitRepoMetadataProvider.FindMergeBase(develop, release);

        fixtureRepository.DumpGraph();

        releaseBranchMergeBase.ShouldNotBeNull().Sha.ShouldBe(expectedReleaseMergeBase);
        developMergeBase.ShouldNotBeNull().Sha.ShouldBe(expectedDevelopMergeBase);
    }

    [Test]
    public void FindsCorrectMergeBaseForForwardMergeMovesOn()
    {
        //*9dfb8b4 49 minutes ago(develop)
        //*54f21b2 53 minutes ago
        //    |\
        //    | | *a219831 51 minutes ago(HEAD -> release-2.0.0)
        //    | |/
        //    | *4441531 54 minutes ago
        //    | *89840df 56 minutes ago
        //    |/
        //*91bf945 58 minutes ago(main)
        using var fixture = new EmptyRepositoryFixture();
        fixture.MakeACommit("initial");
        fixture.BranchTo("develop");
        var expectedReleaseMergeBase = fixture.Repository.Head.Tip.Sha;

        // Create release from develop
        fixture.BranchTo("release-2.0.0");

        // Make some commits on release
        fixture.MakeACommit("release 1");
        fixture.MakeACommit("release 2");
        var expectedDevelopMergeBase = fixture.Repository.Head.Tip.Sha;

        // First forward merge release to develop
        fixture.Checkout("develop");
        fixture.MergeNoFF("release-2.0.0");

        // Make some new commit on release
        fixture.Checkout("release-2.0.0");
        fixture.MakeACommit("release 3 - after first merge");

        // Make new commit on develop
        fixture.Checkout("develop");
        // Checkout to release (no new commits)
        fixture.MakeACommit("develop after merge");

        // Checkout to release (no new commits)
        fixture.Checkout("release-2.0.0");

        using var fixtureRepository = fixture.Repository.ToGitRepository();
        var develop = fixtureRepository.FindBranch("develop");
        var release = fixtureRepository.FindBranch("release-2.0.0");
        var gitRepoMetadataProvider = new RepositoryStore(this.logger, fixtureRepository);

        var releaseBranchMergeBase = gitRepoMetadataProvider.FindMergeBase(release, develop);

        var developMergeBase = gitRepoMetadataProvider.FindMergeBase(develop, release);

        fixtureRepository.DumpGraph();

        releaseBranchMergeBase.ShouldNotBeNull().Sha.ShouldBe(expectedReleaseMergeBase);
        developMergeBase.ShouldNotBeNull().Sha.ShouldBe(expectedDevelopMergeBase);
    }

    [Test]
    public void FindsCorrectMergeBaseForMultipleForwardMerges()
    {
        //*403b294 44 minutes ago(develop)
        //|\
        //| *306b243 45 minutes ago(HEAD -> release-2.0.0)
        //| *4cf5969 47 minutes ago
        //| *4814083 51 minutes ago
        //* | cddd3cc 49 minutes ago
        //* | 2b2b52a 53 minutes ago
        //|\ \
        //| |/
        //| *8113776 54 minutes ago
        //| *3c0235e 56 minutes ago
        //|/
        //*f6f1283 58 minutes ago(main)

        using var fixture = new EmptyRepositoryFixture();
        fixture.MakeACommit("initial");
        fixture.BranchTo("develop");
        var expectedReleaseMergeBase = fixture.Repository.Head.Tip.Sha;

        // Create release from develop
        fixture.BranchTo("release-2.0.0");

        // Make some commits on release
        fixture.MakeACommit("release 1");
        fixture.MakeACommit("release 2");

        // First forward merge release to develop
        fixture.Checkout("develop");
        fixture.MergeNoFF("release-2.0.0");

        // Make some new commit on release
        fixture.Checkout("release-2.0.0");
        fixture.MakeACommit("release 3 - after first merge");

        // Make new commit on develop
        fixture.Checkout("develop");
        // Checkout to release (no new commits)
        fixture.Checkout("release-2.0.0");
        fixture.Checkout("develop");
        fixture.MakeACommit("develop after merge");

        // Checkout to release (no new commits)
        fixture.Checkout("release-2.0.0");

        // Make some new commit on release
        fixture.MakeACommit("release 4");
        fixture.MakeACommit("release 5");
        var expectedDevelopMergeBase = fixture.Repository.Head.Tip.Sha;

        // Second merge release to develop
        fixture.Checkout("develop");
        fixture.MergeNoFF("release-2.0.0");

        // Checkout to release (no new commits)
        fixture.Checkout("release-2.0.0");

        using var fixtureRepository = fixture.Repository.ToGitRepository();
        var develop = fixtureRepository.FindBranch("develop");
        var release = fixtureRepository.FindBranch("release-2.0.0");

        var gitRepoMetadataProvider = new RepositoryStore(this.logger, fixtureRepository);

        var releaseBranchMergeBase = gitRepoMetadataProvider.FindMergeBase(release, develop);

        var developMergeBase = gitRepoMetadataProvider.FindMergeBase(develop, release);

        fixtureRepository.DumpGraph();

        releaseBranchMergeBase.ShouldNotBeNull().Sha.ShouldBe(expectedReleaseMergeBase);
        developMergeBase.ShouldNotBeNull().Sha.ShouldBe(expectedDevelopMergeBase);
    }

    [Test]
    public void GetBranchesContainingCommitThrowsDirectlyOnNullCommit()
    {
        using var fixture = new EmptyRepositoryFixture();
        var fixtureRepository = fixture.Repository.ToGitRepository();
        var gitRepoMetadataProvider = new RepositoryStore(this.logger, fixtureRepository);

        Assert.Throws<ArgumentNullException>(() => gitRepoMetadataProvider.GetBranchesContainingCommit(null!));
    }

    [Test]
    public void FindCommitBranchWasBranchedFromShouldReturnNullIfTheRemoteIsTheOnlySource()
    {
        using var fixture = new RemoteRepositoryFixture();
        fixture.MakeACommit("initial");

        var localRepository = fixture.LocalRepositoryFixture.Repository.ToGitRepository();

        var gitRepoMetadataProvider = new RepositoryStore(this.logger, localRepository);

        var branch = localRepository.FindBranch("main");
        branch.ShouldNotBeNull();

        var configuration = GitFlowConfigurationBuilder.New.Build();
        var branchedCommit = gitRepoMetadataProvider.FindCommitBranchBranchedFrom(branch, configuration);
        branchedCommit.ShouldBe(BranchCommit.Empty);

        var branchedCommits = gitRepoMetadataProvider.FindCommitBranchesBranchedFrom(branch, configuration).ToArray();
        branchedCommits.ShouldBeEmpty();
    }
}
