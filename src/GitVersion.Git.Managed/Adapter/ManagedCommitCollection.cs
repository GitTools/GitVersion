using GitVersion.Extensions;

namespace GitVersion.Git;

internal sealed class ManagedCommitCollection : ICommitCollection, IReachableCommitSearch
{
    private readonly ManagedGitRepository repository;
    private readonly bool fromHead;
    private readonly IReadOnlyList<GitObjectId> include;
    private readonly IReadOnlyList<GitObjectId> exclude;
    private readonly GitRevisionSortStrategies sort;
    private readonly bool firstParentOnly;

    // Memoizes the walk result for the session it was computed against, so repeated
    // enumerations are cheap while mutations (which replace the session) stay visible.
    private (ManagedRepositorySession Session, IReadOnlyList<GitObjectId> Commits)? cached;

    private ManagedCommitCollection(
        ManagedGitRepository repository,
        bool fromHead,
        IReadOnlyList<GitObjectId> include,
        IReadOnlyList<GitObjectId> exclude,
        GitRevisionSortStrategies sort,
        bool firstParentOnly)
    {
        this.repository = repository.NotNull();
        this.fromHead = fromHead;
        this.include = include;
        this.exclude = exclude;
        this.sort = sort;
        this.firstParentOnly = firstParentOnly;
    }

    /// <summary>
    /// The commits reachable from HEAD in reverse chronological order, matching libgit2's
    /// default commit log. HEAD is resolved lazily at enumeration time.
    /// </summary>
    public static ManagedCommitCollection FromHead(ManagedGitRepository repository) =>
        new(repository, fromHead: true, [], [], GitRevisionSortStrategies.Time, firstParentOnly: false);

    /// <summary>
    /// The commits reachable from the given tip in reverse chronological order,
    /// matching libgit2's <c>Branch.Commits</c>.
    /// </summary>
    public static ManagedCommitCollection ReachableFrom(ManagedGitRepository repository, ManagedCommit? tip) =>
        new(repository, fromHead: false, tip is null ? [] : [tip.ObjectId], [], GitRevisionSortStrategies.Time, firstParentOnly: false);

    public IEnumerator<ICommit> GetEnumerator() => GetCommits().GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public IEnumerable<ICommit> GetCommitsPriorTo(DateTimeOffset olderThan)
        => this.SkipWhile(c => c.When > olderThan);

    public IEnumerable<ICommit> QueryBy(CommitFilter commitFilter)
    {
        var includeId = ResolveCommitish(commitFilter.IncludeReachableFrom);
        var excludeId = ResolveCommitish(commitFilter.ExcludeReachableFrom);

        return new ManagedCommitCollection(
            this.repository,
            fromHead: false,
            includeId is { } incl ? [incl] : [],
            excludeId is { } excl ? [excl] : [],
            MapSortStrategies(commitFilter.SortBy),
            commitFilter.FirstParentOnly);
    }

    public IEnumerable<ICommit>? TryGetReachable(IReadOnlyList<ICommit> candidates)
    {
        if (this.include.Count != 1 || this.exclude.Count != 0 || this.firstParentOnly)
        {
            return null;
        }

        var session = this.repository.Session;
        var remaining = new HashSet<GitObjectId>();
        foreach (var candidate in candidates)
        {
            if (candidate is not ManagedCommit commit)
            {
                return null;
            }

            remaining.Add(commit.ObjectId);
        }

        if (this.cached is { } memo && ReferenceEquals(memo.Session, session))
        {
            remaining.ExceptWith(memo.Commits);
        }
        else if (session.Walker.Graph is not { } graph || !RemoveReachable(graph, session.ObjectStore, remaining))
        {
            return null;
        }

        return candidates.Where(commit => !remaining.Contains(((ManagedCommit)commit).ObjectId));
    }

    private bool RemoveReachable(GitCommitGraphIndex graph, GitObjectStore store, HashSet<GitObjectId> remaining)
    {
        var minimum = uint.MaxValue;
        foreach (var id in remaining)
        {
            if (graph.TryGetEntry(id) is not { } candidate)
            {
                return false;
            }

            minimum = Math.Min(minimum, candidate.Generation);
        }

        var pending = new Stack<GitObjectId>();
        var seen = new HashSet<GitObjectId>();
        pending.Push(this.include[0]);
        while (remaining.Count > 0 && pending.TryPop(out var id))
        {
            if (!seen.Add(id))
            {
                continue;
            }

            if (graph.TryGetEntry(id) is not { } entry || !store.ContainsObject(id))
            {
                return false;
            }

            remaining.Remove(id);
            // Parents always have lower generations, regardless of timestamp skew.
            if (entry.Generation > minimum)
            {
                foreach (var parent in entry.Parents)
                {
                    pending.Push(parent);
                }
            }
        }

        return true;
    }

    public IReadOnlyList<ICommit>? TryGetIncrementCommits(ICommit head, ICommit? source, IReadOnlySet<string> excludedShas)
    {
        var session = this.repository.Session;
        if (session.Walker.Graph is not { } graph || head is not ManagedCommit tip
            || source is not (null or ManagedCommit))
        {
            return null;
        }

        return new IncrementWalk(session, graph, excludedShas).Run(tip, source as ManagedCommit);
    }

    private sealed class IncrementWalk(ManagedRepositorySession session, GitCommitGraphIndex graph, IReadOnlySet<string> excludedShas)
    {
        private readonly PriorityQueue<GitObjectId, long> pending = new();
        private readonly Dictionary<GitObjectId, bool> states = [];
        private int visible;

        public IReadOnlyList<ICommit>? Run(ManagedCommit tip, ManagedCommit? source)
        {
            if (!Enqueue(tip.ObjectId, false) || (source is not null && !Enqueue(source.ObjectId, true)))
            {
                return null;
            }

            // Children precede their parents, so all exclusions have propagated by dequeue time.
            var commits = new List<ICommit>();
            while (this.visible > 0)
            {
                var id = this.pending.Dequeue();
                var hidden = this.states[id];
                if (!hidden)
                {
                    this.visible--;
                    commits.Add(session.TryGetWalkCommit(id)!);
                }

                if (graph.TryGetEntry(id)!.Parents.Any(parent => !Enqueue(parent, hidden)))
                {
                    return null;
                }
            }

            return commits;
        }

        private bool Enqueue(GitObjectId id, bool hidden)
        {
            if (this.states.TryGetValue(id, out var wasHidden))
            {
                if (hidden && !wasHidden)
                {
                    this.states[id] = true;
                    this.visible--;
                }

                return true;
            }

            // Long ranges are cheaper to project once and share across base versions.
            const int searchLimit = 1024;
            if (this.states.Count >= searchLimit || graph.TryGetEntry(id) is not { } entry || !session.ObjectStore.ContainsObject(id))
            {
                return false;
            }

            hidden |= excludedShas.Contains(id.ToString());
            this.states.Add(id, hidden);
            this.pending.Enqueue(id, -(long)entry.Generation);
            if (!hidden)
            {
                this.visible++;
            }

            return true;
        }
    }

    private IEnumerable<ICommit> GetCommits()
    {
        var session = this.repository.Session;

        if (this.cached is { } memo && ReferenceEquals(memo.Session, session))
        {
            foreach (var id in memo.Commits)
            {
                yield return session.TryGetWalkCommit(id) ?? session.GetCommit(id);
            }

            yield break;
        }

        var options = CreateWalkOptions(session);
        if (options.Include.Count == 0)
        {
            yield break;
        }

        // FirstOrDefault can stop here. If the caller filters out the tip, resume
        // with the normal walk so equal dates and clock skew keep their ordering.
        var emitTip = options.Sort == GitRevisionSortStrategies.Time && options.Include.Count == 1
            && options.Exclude.Count == 0 && session.Walker.Graph?.IsLatest(options.Include[0]) == true;
        if (emitTip)
        {
            yield return session.GetCommit(options.Include[0]);
        }

        var commits = session.Walker.Walk(options);
        this.cached = (session, commits);
        for (var i = emitTip ? 1 : 0; i < commits.Count; i++)
        {
            yield return session.TryGetWalkCommit(commits[i]) ?? session.GetCommit(commits[i]);
        }
    }

    private GitRevisionWalkOptions CreateWalkOptions(ManagedRepositorySession session)
    {
        var options = new GitRevisionWalkOptions
        {
            Sort = this.sort,
            FirstParentOnly = this.firstParentOnly
        };

        if (this.fromHead)
        {
            if (session.HeadTipId is { } headId)
            {
                options.Include.Add(headId);
            }
        }
        else
        {
            foreach (var id in this.include)
            {
                options.Include.Add(id);
            }
        }

        foreach (var id in this.exclude)
        {
            options.Exclude.Add(id);
        }

        return options;
    }

    private static GitObjectId? ResolveCommitish(ICommitish? item) =>
        item switch
        {
            ManagedCommit commit => commit.ObjectId,
            IBranch branch => (branch.Tip as ManagedCommit)?.ObjectId,
            _ => null
        };

    private static GitRevisionSortStrategies MapSortStrategies(CommitSortStrategies sortBy)
    {
        var result = GitRevisionSortStrategies.None;

        if (sortBy.HasFlag(CommitSortStrategies.Topological))
        {
            result |= GitRevisionSortStrategies.Topological;
        }

        if (sortBy.HasFlag(CommitSortStrategies.Time))
        {
            result |= GitRevisionSortStrategies.Time;
        }

        if (sortBy.HasFlag(CommitSortStrategies.Reverse))
        {
            result |= GitRevisionSortStrategies.Reverse;
        }

        return result;
    }
}
