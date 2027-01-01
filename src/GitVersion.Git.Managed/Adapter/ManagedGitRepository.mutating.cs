using GitVersion.Extensions;

namespace GitVersion.Git;

internal sealed partial class ManagedGitRepository(ILogger<ManagedGitRepository> logger, IGitCliMutator cliMutator) : IMutatingGitRepository, IBranchBatchUpdater
{
    private readonly ILogger<ManagedGitRepository> logger = logger.NotNull();

    internal IGitCliMutator CliMutator { get; } = cliMutator.NotNull();

    public void Clone(string? sourceUrl, string? workdirPath, AuthenticationInfo auth) =>
        CliMutator.Clone(sourceUrl, workdirPath, auth);

    public void Checkout(string commitOrBranchSpec)
    {
        CliMutator.Checkout(CliWorkingDirectory, commitOrBranchSpec);
        Invalidate();
    }

    public void Fetch(string remote, IEnumerable<string> refSpecs, AuthenticationInfo auth, string? logMessage)
    {
        CliMutator.Fetch(CliWorkingDirectory, remote, refSpecs, auth);
        Invalidate();
    }

    public bool TryUpdateBranches(IReadOnlyCollection<BranchUpdate> updates)
    {
        var configurationPath = GitConfigurationAppender.ResolvePath(System.IO.Path.Combine(Session.Layout.CommonDirectory, "config"));
        try
        {
            // The configuration comes first: a branch that exists is skipped by the next run, which would leave it untracked.
            var original = File.ReadAllBytes(configurationPath);
            var updated = updates.Any(update => update.IsNew) ? TrackNewBranches(configurationPath, original, updates) : original;
            try
            {
                CliMutator.UpdateReferences(CliWorkingDirectory, updates.Select(update =>
                    (ReferenceName.FromBranchName(update.BranchName).Canonical, update.Source.TargetIdentifier)));
            }
            catch when (updated != original)
            {
                GitConfigurationAppender.Replace(configurationPath, updated, original);
                throw;
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or LockedFileException or IOException or UnauthorizedAccessException)
        {
            this.logger.LogInformation("Updating {Count} branches at once failed, continuing one by one: {Message}", updates.Count, ex.Message);
            return false;
        }
        finally
        {
            Invalidate();
        }
    }

    private byte[] TrackNewBranches(string configurationPath, byte[] original, IEnumerable<BranchUpdate> updates)
    {
        // The names come from git because only a branch without configuration can be appended, `git config` replaces existing values.
        var configured = CliMutator.GetConfiguredBranches(CliWorkingDirectory);
        var branches = updates.Where(update => update.IsNew).Select(update =>
        {
            var upstream = update.Source.Name.Canonical[ReferenceName.RemoteTrackingBranchPrefix.Length..].Split('/', 2);
            return (Name: update.BranchName, Remote: upstream[0], Merge: ReferenceName.LocalBranchPrefix + upstream[1]);
        }).ToLookup(branch => configured.Contains(branch.Name));

        var updated = branches[false].Any() ? GitConfigurationAppender.AppendBranches(configurationPath, original, branches[false]) : original;
        foreach (var (name, remote, merge) in branches[true])
        {
            CliMutator.SetConfig(CliWorkingDirectory, $"branch.{name}.remote", remote);
            CliMutator.SetConfig(CliWorkingDirectory, $"branch.{name}.merge", merge);
        }
        return updated;
    }

    public void CreateBranchForPullRequestBranch(AuthenticationInfo auth) =>
        PullRequestBranchOperations.CreateBranchForPullRequestBranch(
            this,
            this.logger,
            remoteName => CliMutator.ListRemoteReferences(CliWorkingDirectory, remoteName, auth));
}
