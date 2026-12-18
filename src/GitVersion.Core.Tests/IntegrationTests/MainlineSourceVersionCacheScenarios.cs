using GitVersion.Configuration;
using GitVersion.Git;
using GitVersion.VersionCalculation;

namespace GitVersion.Tests.IntegrationTests;

[TestFixture]
public class MainlineSourceVersionCacheScenarios : TestBase
{
    [Test]
    public void LaterSupportMergeReusesEarlierSourceVersionFromSharedHistory()
    {
        using var fixture = new EmptyRepositoryFixture();
        fixture.MakeATaggedCommit("1.0.0");
        fixture.BranchTo("support/first");
        fixture.MakeACommit("First support change +semver: minor");
        var firstSourceTip = fixture.Repository.Head.Tip.Sha;
        fixture.Checkout(MainBranch);
        fixture.MergeNoFF("support/first");
        // The second source starts after the first merge, so its version calculation replays that merge.
        fixture.BranchTo("support/second");
        fixture.MakeACommit("Second support change +semver: minor");
        fixture.Checkout(MainBranch);
        fixture.MergeNoFF("support/second");

        var configuration = GitFlowConfigurationBuilder.New
            .WithVersionStrategies(VersionStrategies.Mainline)
            .WithDeploymentMode(DeploymentMode.ContinuousDeployment)
            .WithBranch("support", branch => branch.WithLabel("").WithIncrement(IncrementStrategy.Minor))
            .Build();
        var provider = Substitute.For<IConfigurationProvider>();
        provider.Provide(Arg.Any<IReadOnlyDictionary<object, object?>?>()).Returns(configuration);
        using var services = (ServiceProvider)fixture.ConfigureServices((collection, _) =>
        {
            collection.AddSingleton(provider);
            collection.AddSingleton(Options.Create(new GitVersionOptions { WorkingDirectory = fixture.RepositoryPath }));
        });
        services.DiscoverRepository();
        var context = services.GetRequiredService<Lazy<GitVersionContext>>();
        var realFinder = services.GetRequiredService<IIncrementStrategyFinder>();
        var finder = Substitute.For<IIncrementStrategyFinder>();
        finder.GetIncrementForcedByCommit(Arg.Any<ICommit>(), configuration)
            .Returns(call => realFinder.GetIncrementForcedByCommit(call.Arg<ICommit>(), configuration));
        var strategy = new MainlineVersionStrategy(context, services.GetRequiredService<IRepositoryStore>(),
            services.GetRequiredService<ITaggedSemanticVersionService>(), finder, services.GetRequiredService<IEnvironment>());

        var effectiveConfiguration = configuration.GetEffectiveBranchConfiguration(context.Value.CurrentBranch);
        var version = strategy.GetBaseVersions(effectiveConfiguration).Single().GetIncrementedVersion();

        version.ToString().ShouldBe("1.2.0-1");
        // A second source-version calculation would send this commit through increment processing again.
        finder.Received(1).GetIncrementForcedByCommit(Arg.Is<ICommit>(commit => commit.Sha == firstSourceTip), configuration);
    }
}
