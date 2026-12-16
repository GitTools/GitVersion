using System.Diagnostics.CodeAnalysis;
using GitVersion.Configuration;
using GitVersion.Extensions;
using GitVersion.Git;

namespace GitVersion.VersionCalculation.Mainline;

[DebuggerDisplay(
    @"\{ BranchName = {" + nameof(BranchName) + "}, Increment = {" + nameof(Increment) + "}, " +
    "HasSuccessor = {" + nameof(HasSuccessor) + "}, HasPredecessor = {" + nameof(HasPredecessor) + "}, " +
    "HasChildIteration = {" + nameof(HasChildIteration) + "}, Message = {" + nameof(Message) + @"} \}"
)]
internal record MainlineCommit(MainlineIteration Iteration, ICommit? value, ReferenceName BranchName, IBranchConfiguration Configuration, bool IsIgnored = false)
{
    // Ignored nodes retain configuration ancestry, but are invisible to increment rules and
    // their predecessor/successor checks. They cannot become tagged or numeric version sources.
    public bool IsIgnored { get; } = IsIgnored;

    public bool IsPredecessorTheLastCommitOnTrunk(IGitVersionConfiguration configuration)
        => !GetEffectiveConfiguration(configuration).IsMainBranch && Predecessor?.GetEffectiveConfiguration(configuration).IsMainBranch == true;

    public VersionField Increment { get; set; }

    public MainlineIteration Iteration { get; } = Iteration.NotNull();

    public ReferenceName BranchName { get; } = BranchName.NotNull();

    private IBranchConfiguration Configuration { get; } = Configuration.NotNull();

    public bool HasSuccessor => Successor is not null;

    public MainlineCommit? Successor
    {
        get
        {
            var next = this.successor;
            while (next is { IsIgnored: true })
            {
                next = next.successor;
            }
            return next;
        }
    }
    private MainlineCommit? successor;

    public bool HasPredecessor => Predecessor is not null;

    public MainlineCommit? Predecessor
    {
        get
        {
            var previous = this.predecessor;
            while (previous is { IsIgnored: true })
            {
                previous = previous.predecessor;
            }
            return previous;
        }
    }
    private MainlineCommit? predecessor;

    public ICommit Value => IsDummy ? (Successor?.Value)! : value!;

    [MemberNotNullWhen(false, nameof(Value))]
    public bool IsDummy => value is null;

    public string Message => IsDummy ? "<<DUMMY>>" : Value.Message;

    public MainlineIteration? ChildIteration { get; private set; }

    [MemberNotNullWhen(true, nameof(ChildIteration))]
    public bool HasChildIteration => ChildIteration is not null && ChildIteration.Commits.Count != 0;

    public MainlineIteration? ParentIteration => Iteration.ParentIteration;

    public MainlineCommit? ParentCommit => Iteration.ParentCommit;

    [MemberNotNullWhen(true, nameof(ParentIteration), nameof(ParentCommit))]
    private bool HasParentIteration => Iteration.ParentIteration is not null && Iteration.ParentCommit is not null;

    public IReadOnlyCollection<SemanticVersion> SemanticVersions => this.semanticVersions;

    private readonly HashSet<SemanticVersion> semanticVersions = [];

    private EffectiveConfiguration? effectiveConfiguration;

    public EffectiveConfiguration GetEffectiveConfiguration(IGitVersionConfiguration configuration)
    {
        if (this.effectiveConfiguration is not null)
        {
            return this.effectiveConfiguration;
        }

        var branchConfiguration = Configuration;

        var last = Configuration;
        for (var i = this; i is not null; i = i.predecessor)
        {
            if (branchConfiguration.Increment != IncrementStrategy.Inherit)
            {
                break;
            }

            if (i.Configuration != last)
            {
                branchConfiguration = branchConfiguration.Inherit(i.Configuration);
            }

            last = i.Configuration;
        }

        if (branchConfiguration.Increment != IncrementStrategy.Inherit || !HasParentIteration)
        {
            return this.effectiveConfiguration = new EffectiveConfiguration(configuration, branchConfiguration);
        }

        var parentConfiguration = ParentCommit.GetEffectiveConfiguration(configuration);
        branchConfiguration = branchConfiguration.Inherit(parentConfiguration);

        return this.effectiveConfiguration = new EffectiveConfiguration(configuration, branchConfiguration);
    }

    public VersionField GetIncrementForcedByBranch(IGitVersionConfiguration configuration)
    {
        var result = GetEffectiveConfiguration(configuration);
        return result.Increment.ToVersionField();
    }

    public void AddSemanticVersions(params SemanticVersion[] values)
        => AddSemanticVersions((IEnumerable<SemanticVersion>)values);

    public void AddSemanticVersions(IEnumerable<SemanticVersion> values)
    {
        foreach (var semanticVersion in values.NotNull())
        {
            this.semanticVersions.Add(semanticVersion);
        }
    }

    public void AddChildIteration(MainlineIteration iteration) => ChildIteration = iteration.NotNull();

    public MainlineCommit Append(
        ICommit? referenceValue, ReferenceName branchName, IBranchConfiguration configuration, bool isIgnored = false)
    {
        if (this.predecessor is not null)
        {
            throw new InvalidOperationException();
        }

        MainlineCommit commit = new(Iteration, referenceValue, branchName, configuration, isIgnored);
        this.predecessor = commit;
        commit.successor = this;

        return commit;
    }
}
