using GitVersion.Extensions;
using GitVersion.Git;
using GitVersion.Logging;

namespace GitVersion;

internal class BranchesContainingCommitFinder(IRepositoryStore repositoryStore, ILogger logger)
{
    private readonly IRepositoryStore repositoryStore = repositoryStore.NotNull();
    private readonly ILogger logger = logger.NotNull();

    public IEnumerable<IBranch> GetBranchesContainingCommit(ICommit commit, IEnumerable<IBranch>? branches = null, bool onlyTrackedBranches = false)
    {
        commit.NotNull();
        branches ??= [.. this.repositoryStore.Branches];

        // Yielding part is split from the main part of the method to avoid having the exception check performed lazily.
        // Details at https://github.com/GitTools/GitVersion/issues/2755
        return InnerGetBranchesContainingCommit(commit, branches, onlyTrackedBranches);
    }

    private IEnumerable<IBranch> InnerGetBranchesContainingCommit(ICommit commit, IEnumerable<IBranch> branches, bool onlyTrackedBranches)
    {
        using (this.logger.StartIndentedScope($"Getting branches containing the commit '{commit.Id}'."))
        {
            var directBranchHasBeenFound = false;
            this.logger.LogInformation("Trying to find direct remote branches.");
            var branchList = branches.ToList();
            foreach (var branch in branchList.Where(branch => onlyTrackedBranches && branch.IsRemote && branch.Tip?.Sha == commit.Sha))
            {
                directBranchHasBeenFound = true;
                this.logger.LogInformation("Direct branch found: '{Branch}'.", branch);
                yield return branch;
            }

            if (directBranchHasBeenFound)
            {
                yield break;
            }

            this.logger.LogInformation("No direct branches found, searching through {BranchType} branches.", onlyTrackedBranches ? "tracked" : "all");
            foreach (var branch in branchList.Where(b => !onlyTrackedBranches || b.IsTracking))
            {
                this.logger.LogInformation("Searching for commits reachable from '{Branch}'.", branch);

                var commits = this.repositoryStore.GetCommitsReacheableFrom(commit, branch);

                if (!commits.Any())
                {
                    this.logger.LogInformation("The branch '{Branch}' has no matching commits.", branch);
                    continue;
                }

                this.logger.LogInformation("The branch '{Branch}' has a matching commit.", branch);
                yield return branch;
            }
        }
    }
}
