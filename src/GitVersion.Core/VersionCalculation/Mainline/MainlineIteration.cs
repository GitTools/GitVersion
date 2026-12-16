using GitVersion.Configuration;
using GitVersion.Extensions;
using GitVersion.Git;

namespace GitVersion.VersionCalculation.Mainline;

[DebuggerDisplay(
    @"\{ Id = {" + nameof(Id) + "}, " +
    "BranchName = {" + nameof(BranchName) + "}, " +
    "Depth = {" + nameof(Depth) + "}, " +
    "NumberOfCommits = {" + nameof(NumberOfCommits) + "}" + @"} \}"
)]
internal record MainlineIteration
{
    public IBranchConfiguration Configuration { get; }

    private EffectiveConfiguration? effectiveConfiguration;

    public EffectiveConfiguration GetEffectiveConfiguration(IGitVersionConfiguration configuration)
    {
        if (this.effectiveConfiguration is not null)
        {
            return this.effectiveConfiguration;
        }

        var branchConfiguration = Configuration;

        if (branchConfiguration.Increment != IncrementStrategy.Inherit || this.commits.LastOrDefault() is not { } commit)
        {
            return this.effectiveConfiguration = new EffectiveConfiguration(configuration, branchConfiguration);
        }

        var parentConfiguration = commit.GetEffectiveConfiguration(configuration);
        branchConfiguration = branchConfiguration.Inherit(parentConfiguration);

        return this.effectiveConfiguration = new EffectiveConfiguration(configuration, branchConfiguration);
    }

    public MainlineIteration? ParentIteration { get; }

    public MainlineCommit? ParentCommit { get; }

    public string Id { get; }

    public ReferenceName BranchName { get; }

    public int Depth { get; }

    public int NumberOfCommits => Commits.Count;

    public IReadOnlyCollection<MainlineCommit> Commits => this.includedCommits;
    private readonly Stack<MainlineCommit> commits = new();
    private readonly Stack<MainlineCommit> includedCommits = new();

    private readonly Dictionary<ICommit, MainlineCommit> commitLookup = [];

    public MainlineIteration(string id, ReferenceName branchName, IBranchConfiguration configuration,
        MainlineIteration? parentIteration, MainlineCommit? parentCommit)
    {
        Id = id.NotNullOrEmpty();
        Depth = (parentIteration?.Depth ?? 0) + 1;
        BranchName = branchName.NotNull();
        Configuration = configuration.NotNull();
        ParentIteration = parentIteration;
        ParentCommit = parentCommit;
    }

    public MainlineCommit CreateCommit(
        ICommit? value, ReferenceName branchName, IBranchConfiguration configuration, bool isIgnored = false)
    {
        var commit = this.commits.Count != 0
            ? this.commits.Peek().Append(value, branchName, configuration, isIgnored)
            : new MainlineCommit(this, value, branchName, configuration, isIgnored);
        this.commits.Push(commit);
        if (!isIgnored)
        {
            this.includedCommits.Push(commit);
        }

        if (value is not null)
        {
            this.commitLookup.Add(value, commit);
        }

        return commit;
    }

    public MainlineCommit? FindCommit(ICommit commit)
    {
        commit.NotNull();

        this.commitLookup.TryGetValue(commit, out var result);
        return result;
    }
}
