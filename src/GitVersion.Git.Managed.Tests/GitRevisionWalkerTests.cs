using LibGit2Sharp;
using Microsoft.Extensions.Logging.Abstractions;

namespace GitVersion.Git.Managed.Tests;

/// <summary>
/// Validates <see cref="GitRevisionWalker"/> ordering and merge-base results against libgit2
/// (via LibGit2Sharp) on the same fixture repositories — the parity GitVersion's version
/// calculation depends on.
/// </summary>
[TestFixture]
public class GitRevisionWalkerTests
{
    private static readonly string[] SortCombinations =
    [
        "None",
        "Time",
        "Topological",
        "Topological, Time",
        "Topological, Reverse",
        "Time, Reverse",
        "Topological, Time, Reverse"
    ];

    [TestCaseSource(nameof(SortCombinations))]
    public void LinearHistoryMatchesLibGit2(string sortName)
    {
        var sort = Enum.Parse<GitRevisionSortStrategies>(sortName);
        using var repository = CreateLinearRepository();

        AssertWalkParity(repository, new() { Sort = sort }, head: true);
    }

    [TestCaseSource(nameof(SortCombinations))]
    public void MergedHistoryMatchesLibGit2(string sortName)
    {
        var sort = Enum.Parse<GitRevisionSortStrategies>(sortName);
        using var repository = CreateMergedRepository();

        AssertWalkParity(repository, new() { Sort = sort }, head: true);
    }

    [TestCaseSource(nameof(SortCombinations))]
    public void MergedHistoryWithExcludesMatchesLibGit2(string sortName)
    {
        var sort = Enum.Parse<GitRevisionSortStrategies>(sortName);
        using var repository = CreateMergedRepository();
        var excluded = repository.RevParse("v0");

        var options = new GitRevisionWalkOptions { Sort = sort };
        options.Include.Add(repository.ResolveId("HEAD"));
        options.Exclude.Add(GitObjectId.Parse(excluded));

        AssertWalkParity(repository, options, head: false, excludeSha: excluded);
    }

    [TestCaseSource(nameof(SortCombinations))]
    public void EqualCommitterTimestampsMatchLibGit2(string sortName)
    {
        var sort = Enum.Parse<GitRevisionSortStrategies>(sortName);
        using var repository = CreateEqualTimestampRepository();

        AssertWalkParity(repository, new() { Sort = sort }, head: true);
    }

    [TestCaseSource(nameof(SortCombinations))]
    public void CrissCrossHistoryMatchesLibGit2(string sortName)
    {
        var sort = Enum.Parse<GitRevisionSortStrategies>(sortName);
        using var repository = CreateCrissCrossRepository();

        AssertWalkParity(repository, new() { Sort = sort }, head: true);
    }

    [TestCaseSource(nameof(SortCombinations))]
    public void OctopusMergeMatchesLibGit2(string sortName)
    {
        var sort = Enum.Parse<GitRevisionSortStrategies>(sortName);
        using var repository = CreateOctopusRepository();

        AssertWalkParity(repository, new() { Sort = sort }, head: true);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FirstParentWalksMatchLibGit2(bool withExclude)
    {
        using var repository = CreateMergedRepository();

        var options = new GitRevisionWalkOptions { FirstParentOnly = true };
        options.Include.Add(repository.ResolveId("HEAD"));
        string? excluded = null;

        if (withExclude)
        {
            excluded = repository.RevParse("v0");
            options.Exclude.Add(GitObjectId.Parse(excluded));
        }

        AssertWalkParity(repository, options, head: false, excludeSha: excluded);
    }

    [Test]
    public void MultipleIncludesMatchLibGit2()
    {
        using var repository = CreateMergedRepository();
        // Include two historic points rather than the merged tip.
        var first = repository.RevParse("HEAD^1^");
        var second = repository.RevParse("HEAD^2");

        var options = new GitRevisionWalkOptions { Sort = GitRevisionSortStrategies.Topological | GitRevisionSortStrategies.Time };
        options.Include.Add(GitObjectId.Parse(first));
        options.Include.Add(GitObjectId.Parse(second));

        using var store = repository.OpenObjectStore();
        var actual = new GitRevisionWalker(store).Walk(options).Select(id => id.ToString()).ToList();

        using var libgit2 = new Repository(repository.RepositoryPath);
        var filter = new global::LibGit2Sharp.CommitFilter
        {
            IncludeReachableFrom = new[] { first, second },
            SortBy = global::LibGit2Sharp.CommitSortStrategies.Topological | global::LibGit2Sharp.CommitSortStrategies.Time
        };
        var expected = libgit2.Commits.QueryBy(filter).Select(commit => commit.Sha).ToList();

        actual.ShouldBe(expected);
    }

    [Test]
    public void FindsTheMergeBaseOfDivergedBranches()
    {
        using var repository = CreateMergedRepository();

        AssertMergeBaseParity(repository, repository.RevParse("main"), repository.RevParse("feature"));
    }

    [Test]
    public void FindsTheMergeBaseOfCrissCrossBranches()
    {
        using var repository = CreateCrissCrossRepository();

        AssertMergeBaseParity(repository, repository.RevParse("main"), repository.RevParse("dev"));
        AssertMergeBaseParity(repository, repository.RevParse("dev"), repository.RevParse("main"));
    }

    [Test]
    public void TheMergeBaseOfACommitAndItsAncestorIsTheAncestor()
    {
        using var repository = CreateLinearRepository();
        var ancestor = repository.RevParse("HEAD~3");
        var tip = repository.RevParse("HEAD");

        using var store = repository.OpenObjectStore();
        var walker = new GitRevisionWalker(store);

        walker.FindMergeBase(GitObjectId.Parse(tip), GitObjectId.Parse(ancestor)).ShouldBe(GitObjectId.Parse(ancestor));
        walker.FindMergeBase(GitObjectId.Parse(ancestor), GitObjectId.Parse(tip)).ShouldBe(GitObjectId.Parse(ancestor));
        walker.FindMergeBase(GitObjectId.Parse(tip), GitObjectId.Parse(tip)).ShouldBe(GitObjectId.Parse(tip));
    }

    [Test]
    public void UnrelatedHistoriesHaveNoMergeBase()
    {
        using var repository = new GitTestRepository();
        repository.WriteFile("a.txt", "a\n");
        var main = repository.Commit("on main");
        repository.Run("checkout", "-q", "--orphan", "detached-root");
        repository.WriteFile("b.txt", "b\n");
        var orphan = repository.Commit("orphan root");

        using var store = repository.OpenObjectStore();
        new GitRevisionWalker(store)
            .FindMergeBase(GitObjectId.Parse(main), GitObjectId.Parse(orphan))
            .ShouldBeNull();
    }

    [Test]
    public void WalksUpToTheShallowBoundary()
    {
        using var repository = CreateLinearRepository();
        using var clone = new TempDirectory();
        repository.Run("clone", "-q", "--depth", "2", "file://" + repository.RepositoryPath, clone.FullPath);

        var layout = GitRepositoryLayout.Discover(clone.FullPath);
        using var store = layout.CreateObjectStore();

        var options = new GitRevisionWalkOptions();
        options.Include.Add(layout.CreateReferenceStore().ResolveToObjectId("HEAD")!.Value);

        // The commits listed in .git/shallow are grafted parentless, so the walk stops
        // exactly at the boundary instead of chasing the missing parents.
        new GitRevisionWalker(store, layout.ReadShallowCommits().ToHashSet()).Walk(options).Count.ShouldBe(2);
    }

    [Test]
    public void TheShallowBoundaryWinsOverPresentParentObjects()
    {
        // A .git/shallow file naming a mid-history commit of a full repository: the parent
        // objects exist, but git and libgit2 honor the graft and stop at the boundary anyway.
        using var repository = CreateLinearRepository();
        var boundary = repository.RevParse("HEAD~2");
        File.WriteAllText(Path.Combine(repository.GitDirectory, "shallow"), boundary + "\n");

        var layout = GitRepositoryLayout.Discover(repository.RepositoryPath);
        using var store = layout.CreateObjectStore();

        var options = new GitRevisionWalkOptions();
        options.Include.Add(repository.ResolveId("HEAD"));

        var walker = new GitRevisionWalker(store, layout.ReadShallowCommits().ToHashSet());
        var walked = walker.Walk(options);

        walked.Count.ShouldBe(3);
        walked[^1].ShouldBe(GitObjectId.Parse(boundary));
        walker.TryLoadCommit(walked[^1]).ShouldNotBeNull().Parents.ShouldBeEmpty();
    }

    [Test]
    public void AMissingParentObjectFailsTheWalkInsteadOfTruncatingHistory()
    {
        using var repository = CreateLinearRepository();
        var missingParent = repository.RevParse("HEAD~2");
        DeleteLooseObject(repository, missingParent);

        using var store = repository.OpenObjectStore();
        var options = new GitRevisionWalkOptions();
        options.Include.Add(repository.ResolveId("HEAD"));

        // Without a shallow boundary explaining the gap, the repository is corrupt: libgit2
        // fails the walk on a missing parent, and truncating silently would yield a wrong version.
        var exception = Should.Throw<GitObjectStoreException>(() => new GitRevisionWalker(store).Walk(options));

        exception.ObjectNotFound.ShouldBeTrue();
        exception.Message.ShouldContain(missingParent);
    }

    [Test]
    public void StaleGraphCannotHideAMissingAncestorOrSeed()
    {
        using var repository = CreateLinearRepository();
        repository.Run("commit-graph", "write", "--reachable");
        var tip = repository.ResolveId("HEAD");
        var missing = repository.ResolveId("HEAD~2");
        var ancestor = repository.ResolveId("HEAD~4");
        DeleteLooseObject(repository, missing.ToString());

        using var store = repository.OpenObjectStore();
        var graph = GitCommitGraphIndex.TryOpen(repository.GitDirectory).ShouldNotBeNull();
        var walker = new GitRevisionWalker(store, commitGraph: new(() => graph));
        Should.Throw<GitObjectStoreException>(() => walker.Walk(new() { Include = { tip } }))
            .Message.ShouldContain(missing.ToString());
        Should.Throw<GitObjectStoreException>(() => walker.Walk(new() { Include = { missing } }))
            .ObjectNotFound.ShouldBeTrue();
        Should.Throw<GitObjectStoreException>(() => walker.FindMergeBase(tip, ancestor))
            .Message.ShouldContain(missing.ToString());
    }

    [Test]
    public void WalkingFromAMissingCommitFails()
    {
        using var repository = CreateLinearRepository();
        using var store = repository.OpenObjectStore();

        var options = new GitRevisionWalkOptions();
        options.Include.Add(GitObjectId.Parse("0123456789012345678901234567890123456789"));

        // libgit2's revwalk push fails on a missing commit; emitting a walk
        // containing a null commit instead would blow up far from the cause.
        Should.Throw<GitObjectStoreException>(() => new GitRevisionWalker(store).Walk(options));
    }

    private static void AssertWalkParity(GitTestRepository repository, GitRevisionWalkOptions options, bool head, string? excludeSha = null)
    {
        if (head)
        {
            options.Include.Add(repository.ResolveId("HEAD"));
        }

        using var store = repository.OpenObjectStore();
        var actual = new GitRevisionWalker(store).Walk(options).Select(id => id.ToString()).ToList();

        using var libgit2 = new Repository(repository.RepositoryPath);
        var filter = new global::LibGit2Sharp.CommitFilter
        {
            IncludeReachableFrom = options.Include[0].ToString(),
            SortBy = ToLibGit2Sort(options.Sort),
            FirstParentOnly = options.FirstParentOnly
        };

        if (excludeSha is not null)
        {
            filter.ExcludeReachableFrom = excludeSha;
        }

        var expected = libgit2.Commits.QueryBy(filter).Select(commit => commit.Sha).ToList();

        actual.ShouldBe(expected, $"sort: {options.Sort}, firstParent: {options.FirstParentOnly}, exclude: {excludeSha}");
        actual.ShouldNotBeEmpty();

        repository.Run("commit-graph", "write", "--reachable");
        var graph = GitCommitGraphIndex.TryOpen(repository.GitDirectory).ShouldNotBeNull();
        var indexed = new GitRevisionWalker(store, commitGraph: new(() => graph));
        indexed.Walk(options).Select(id => id.ToString()).ShouldBe(expected);
    }

    private static void AssertMergeBaseParity(GitTestRepository repository, string first, string second)
    {
        using var store = repository.OpenObjectStore();
        var actual = new GitRevisionWalker(store).FindMergeBase(GitObjectId.Parse(first), GitObjectId.Parse(second));

        using var libgit2 = new Repository(repository.RepositoryPath);
        var expected = libgit2.ObjectDatabase.FindMergeBase(libgit2.Lookup<Commit>(first), libgit2.Lookup<Commit>(second));

        expected.ShouldNotBeNull();
        actual.ShouldNotBeNull();
        actual.Value.ToString().ShouldBe(expected.Sha);

        repository.Run("commit-graph", "write", "--reachable");
        var graph = GitCommitGraphIndex.TryOpen(repository.GitDirectory).ShouldNotBeNull();
        var accelerated = new GitRevisionWalker(store, commitGraph: new(() => graph));
        accelerated.FindMergeBase(GitObjectId.Parse(first), GitObjectId.Parse(second)).ShouldBe(actual);
    }

    [Test]
    public void CommitGraphUsesTopologicalLevelsAndHandlesUnindexedTips()
    {
        using var repository = CreateLinearRepository();
        repository.Run("commit-graph", "write", "--reachable");
        var graph = GitCommitGraphIndex.TryOpen(repository.GitDirectory).ShouldNotBeNull();
        var tip = repository.ResolveId("HEAD");
        var parent = repository.ResolveId("HEAD^");
        var entry = graph.TryGetEntry(tip).ShouldNotBeNull();
        entry.Parents.ToArray().ShouldBe(new[] { parent });
        entry.Generation.ShouldBe(graph.TryGetEntry(parent).ShouldNotBeNull().Generation + 1);
        entry.Time.ShouldBe(long.Parse(repository.Run("show", "-s", "--format=%ct", "HEAD").Trim(), System.Globalization.CultureInfo.InvariantCulture));

        repository.WriteFile("new.txt", "new");
        var newTip = GitObjectId.Parse(repository.Commit("not yet in the graph"));
        graph.TryGetEntry(newTip).ShouldBeNull();

        using var store = repository.OpenObjectStore();
        var accelerated = new GitRevisionWalker(store, commitGraph: new(() => graph));
        accelerated.FindMergeBase(tip, parent).ShouldBe(parent);
        accelerated.FindMergeBase(newTip, parent).ShouldBe(parent);
    }

    [Test]
    public void CommitGraphPreservesMergeParentOrder()
    {
        using var repository = CreateMergedRepository();
        repository.Run("commit-graph", "write", "--reachable");
        var graph = GitCommitGraphIndex.TryOpen(repository.GitDirectory).ShouldNotBeNull();
        var entry = graph.TryGetEntry(repository.ResolveId("HEAD")).ShouldNotBeNull();
        entry.Parents.ToArray().ShouldBe(new[] { repository.ResolveId("HEAD^1"), repository.ResolveId("HEAD^2") });
    }

    [Test]
    public void OctopusMergeFallsBackToObjectStore()
    {
        using var repository = CreateOctopusRepository();
        repository.Run("commit-graph", "write", "--reachable");
        var graph = GitCommitGraphIndex.TryOpen(repository.GitDirectory).ShouldNotBeNull();
        var tip = repository.ResolveId("HEAD");
        graph.TryGetEntry(tip).ShouldBeNull();

        using var store = repository.OpenObjectStore();
        var walker = new GitRevisionWalker(store, commitGraph: new(() => graph));
        walker.FindMergeBase(tip, repository.ResolveId("b2")).ShouldBe(repository.ResolveId("b2"));
    }

    [Test]
    public void IndexedHistoryPreservesTipContinuationAndCommitDetails()
    {
        using var repository = CreateLinearRepository();
        repository.Run("commit-graph", "write", "--reachable");
        using var managed = OpenManaged(repository);
        var commits = managed.Head.Commits;
        var graph = managed.Session.Walker.Graph.ShouldNotBeNull();
        graph.IsLatest(repository.ResolveId("HEAD")).ShouldBeTrue();
        graph.IsLatest(repository.ResolveId("HEAD^")).ShouldBeFalse();
        var tip = commits.First();
        tip.Sha.ShouldBe(repository.RevParse("HEAD"));
        var parent = commits.Skip(1).First();
        parent.Sha.ShouldBe(repository.RevParse("HEAD^"));
        parent.Message.TrimEnd().ShouldBe(repository.Run("show", "-s", "--format=%B", "HEAD^").TrimEnd());
        parent.When.Offset.ShouldBe(TimeSpan.FromHours(2));
        parent.Parents.Single().Sha.ShouldBe(repository.RevParse("HEAD~2"));
        commits.First().ShouldBeSameAs(tip);
    }

    private static ManagedGitRepository OpenManaged(GitTestRepository repository)
    {
        var managed = new ManagedGitRepository(
            NullLogger<ManagedGitRepository>.Instance,
            new GitCliMutator(NullLogger<GitCliMutator>.Instance, new GitCliExecutor(NullLogger<GitCliExecutor>.Instance)));
        managed.DiscoverRepository(repository.GitDirectory);
        return managed;
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ReachableCandidatesRespectBranchAncestryAndInputOrder(bool cached)
    {
        using var repository = CreateMergedRepository();
        repository.Run("commit-graph", "write", "--reachable");
        using var managed = OpenManaged(repository);
        var session = managed.Session;
        var feature = session.GetCommit(repository.ResolveId("feature"));
        var main = session.GetCommit(repository.ResolveId("HEAD^1"));
        var root = session.GetCommit(repository.ResolveId("v0"));
        var branch = ManagedCommitCollection.ReachableFrom(managed, feature);
        if (cached)
        {
            branch.ToArray().Length.ShouldBe(3);
        }

        ICommit[] candidates = [root, main, feature];
        branch.TryGetReachable(candidates).ShouldNotBeNull().ShouldBe(new ICommit[] { root, feature });
        var merged = (IReachableCommitSearch)managed.Head.Commits;
        merged.TryGetReachable(candidates).ShouldNotBeNull().ShouldBe(candidates);
    }

    [Test]
    public void ReachableCandidatesFallBackForUnindexedTip()
    {
        using var repository = CreateLinearRepository();
        repository.Run("commit-graph", "write", "--reachable");
        repository.WriteFile("extra.txt", "extra");
        repository.Commit("unindexed");
        using var managed = OpenManaged(repository);
        var search = (IReachableCommitSearch)managed.Head.Commits;
        search.TryGetReachable([managed.Session.GetCommit(repository.ResolveId("HEAD^"))]).ShouldBeNull();
    }

    [TestCase("HEAD", null, "feature")]
    [TestCase("HEAD", "feature", "HEAD^1")]
    [TestCase("HEAD", null, "HEAD")]
    [TestCase("feature", null, "HEAD^1")]
    [TestCase("feature", "HEAD^1", "HEAD")]
    [TestCase("HEAD", "HEAD", "feature")]
    public void IncrementSearchMatchesVisibleRevisionRange(string head, string? source, string tag)
    {
        using var repository = CreateMergedRepository();
        repository.Run("commit-graph", "write", "--reachable");
        using var managed = OpenManaged(repository);
        var search = (IReachableCommitSearch)managed.Commits;
        var tip = managed.Session.GetCommit(repository.ResolveId(head));
        var start = source is null ? null : managed.Session.GetCommit(repository.ResolveId(source));
        var actual = search.TryGetIncrementCommits(tip, start, new HashSet<string> { repository.RevParse(tag) });

        // An unreachable tag must not remove shared ancestors. A base always does.
        var args = new List<string> { "rev-list", head };
        if (head == "HEAD")
        {
            args.Add("^" + tag);
        }

        if (source is not null)
        {
            args.Add("^" + source);
        }

        var expected = repository.Run([.. args]).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        actual.ShouldNotBeNull().Select(commit => commit.Sha).Order().ShouldBe(expected.Order());
    }

    [Test]
    public void CorruptCommitGraphIsIgnored()
    {
        using var repository = CreateLinearRepository();
        repository.Run("commit-graph", "write", "--reachable");
        var path = Path.Combine(repository.ObjectsDirectory, "info", "commit-graph");
        File.SetAttributes(path, FileAttributes.Normal);
        var data = File.ReadAllBytes(path);
        data[^1] ^= 0xff;
        File.WriteAllBytes(path, data);

        GitCommitGraphIndex.TryOpen(repository.GitDirectory).ShouldBeNull();
    }

    private static global::LibGit2Sharp.CommitSortStrategies ToLibGit2Sort(GitRevisionSortStrategies sort)
    {
        var result = global::LibGit2Sharp.CommitSortStrategies.None;

        if (sort.HasFlag(GitRevisionSortStrategies.Topological))
        {
            result |= global::LibGit2Sharp.CommitSortStrategies.Topological;
        }

        if (sort.HasFlag(GitRevisionSortStrategies.Time))
        {
            result |= global::LibGit2Sharp.CommitSortStrategies.Time;
        }

        if (sort.HasFlag(GitRevisionSortStrategies.Reverse))
        {
            result |= global::LibGit2Sharp.CommitSortStrategies.Reverse;
        }

        return result;
    }

    private static void DeleteLooseObject(GitTestRepository repository, string sha)
    {
        // Git marks loose object files read-only; reset the attribute so the delete
        // succeeds on Windows.
        var path = Path.Combine(repository.ObjectsDirectory, sha[..2], sha[2..]);
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
    }

    private static GitTestRepository CreateLinearRepository()
    {
        var repository = new GitTestRepository();

        for (var i = 0; i < 6; i++)
        {
            repository.WriteFile("file.txt", $"content {i}\n");
            repository.Commit($"commit {i}");

            if (i == 0)
            {
                repository.Run("tag", "v0");
            }
        }

        return repository;
    }

    private static GitTestRepository CreateMergedRepository()
    {
        var repository = new GitTestRepository();
        repository.WriteFile("main.txt", "0\n");
        repository.Commit("main 0");
        repository.Run("tag", "v0");

        repository.Run("checkout", "-q", "-b", "feature");
        repository.WriteFile("feature.txt", "1\n");
        repository.Commit("feature 1");
        repository.WriteFile("feature.txt", "2\n");
        repository.Commit("feature 2");

        repository.Run("checkout", "-q", "main");
        repository.WriteFile("main.txt", "1\n");
        repository.Commit("main 1");
        repository.WriteFile("main.txt", "2\n");
        repository.Commit("main 2");

        repository.Merge("feature");
        return repository;
    }

    private static GitTestRepository CreateEqualTimestampRepository()
    {
        var repository = new GitTestRepository();
        repository.WriteFile("main.txt", "0\n");
        repository.Commit("main 0");

        repository.Run("checkout", "-q", "-b", "feature");
        repository.WriteFile("feature.txt", "1\n");
        repository.Commit("feature 1", advanceClock: false);
        repository.WriteFile("feature.txt", "2\n");
        repository.Commit("feature 2", advanceClock: false);

        repository.Run("checkout", "-q", "main");
        repository.WriteFile("main.txt", "1\n");
        repository.Commit("main 1", advanceClock: false);
        repository.WriteFile("main.txt", "2\n");
        repository.Commit("main 2", advanceClock: false);

        repository.Merge("feature", advanceClock: false);
        return repository;
    }

    private static GitTestRepository CreateCrissCrossRepository()
    {
        var repository = new GitTestRepository();
        repository.WriteFile("main.txt", "0\n");
        repository.Commit("root");

        repository.Run("checkout", "-q", "-b", "dev");
        repository.WriteFile("dev.txt", "1\n");
        var devCommit = repository.Commit("dev 1");

        repository.Run("checkout", "-q", "main");
        repository.WriteFile("main.txt", "1\n");
        var mainCommit = repository.Commit("main 1");

        // Merge in both directions to create a criss-cross: two best common ancestors.
        repository.Merge(devCommit);
        repository.Run("checkout", "-q", "dev");
        repository.Merge(mainCommit);

        return repository;
    }

    private static GitTestRepository CreateOctopusRepository()
    {
        var repository = new GitTestRepository();
        repository.WriteFile("main.txt", "0\n");
        repository.Commit("root");

        foreach (var branch in new[] { "b1", "b2" })
        {
            repository.Run("checkout", "-q", "-b", branch, "main");
            repository.WriteFile($"{branch}.txt", "1\n");
            repository.Commit($"{branch} 1");
        }

        repository.Run("checkout", "-q", "main");
        repository.WriteFile("main.txt", "1\n");
        repository.Commit("main 1");
        repository.Merge("b1", "b2");

        return repository;
    }
}
