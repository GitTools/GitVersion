using GitVersion.Configuration;
using GitVersion.Git;

namespace GitVersion;

/// <summary>
/// Provides increment ranges using graph reachability or a shared revision walk.
/// </summary>
/// <remarks>
/// This is deliberately kept out of the public <see cref="IRepositoryStore"/>: it trades guarantees which that
/// interface makes (a stable order for equally timed commits, no caching assumptions about the arguments) for
/// speed, and adding a member to a public interface would break every external implementation of it. Callers
/// therefore have to treat it as optional and fall back to <see cref="IRepositoryStore.GetCommitLog"/> when the
/// store they were given does not implement it.
/// </remarks>
internal interface ICachedCommitLogProvider
{
    /// <summary>
    /// Returns the commits reachable between <paramref name="baseVersionSource"/> and <paramref name="currentCommit"/>,
    /// respecting ignore rules, with the commits identified by <paramref name="excludedShas"/> and all of their
    /// ancestors left out as well. The ancestor walk of <paramref name="excludedShas"/> stops at ignored commits,
    /// whereas the one of <paramref name="baseVersionSource"/> passes through them.
    /// </summary>
    /// <remarks>
    /// The order may differ from a revision walk. Replay in walk order for order-sensitive resets.
    /// The fallback caches masks by set identity, so callers must leave the set unchanged.
    /// </remarks>
    IReadOnlyList<ICommit> GetIncrementCommits(
        ICommit? baseVersionSource, ICommit currentCommit, IIgnoreConfiguration ignore, IReadOnlySet<string> excludedShas);
}
