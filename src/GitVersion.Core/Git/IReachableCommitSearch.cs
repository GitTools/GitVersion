namespace GitVersion.Git;

/// <summary>Optional graph searches. A null result requests the normal walk.</summary>
internal interface IReachableCommitSearch
{
    /// <summary>Filters candidates in input order.</summary>
    IEnumerable<ICommit>? TryGetReachable(IReadOnlyList<ICommit> candidates);

    /// <summary>Returns the increment range in generation order, excluding reachable tags and their ancestors.</summary>
    IReadOnlyList<ICommit>? TryGetIncrementCommits(ICommit head, ICommit? source, IReadOnlySet<string> excludedShas);
}
