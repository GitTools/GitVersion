using GitVersion.Extensions;

namespace GitVersion.Git;

internal sealed partial class ManagedGitRepository(ILogger<ManagedGitRepository> logger, IGitCliMutator cliMutator) : IMutatingGitRepository
{
    private readonly ILogger<ManagedGitRepository> logger = logger.NotNull();

    internal IGitCliMutator CliMutator { get; } = cliMutator.NotNull();

    public void Clone(string? sourceUrl, string? workdirPath, AuthenticationInfo auth) =>
        CliMutator.Clone(sourceUrl, workdirPath, auth);

    void IMutatingGitRepository.PartialClone(string? sourceUrl, string? gitDirectory, AuthenticationInfo authentication, DynamicCloneMode mode) =>
        CliMutator.PartialClone(sourceUrl, gitDirectory, authentication, mode);

    void IMutatingGitRepository.SelectBranchWithoutCheckout(string canonicalName)
    {
        var otherLocalBranches = Branches.Where(branch => !branch.IsRemote && branch.Name.Canonical != canonicalName)
            .Select(branch => branch.Name.Canonical).ToArray();
        CliMutator.CreateSymbolicReference(CliWorkingDirectory, "HEAD", canonicalName);
        foreach (var branch in otherLocalBranches)
        {
            CliMutator.DeleteReference(CliWorkingDirectory, branch);
        }
        Invalidate();
    }

    void IMutatingGitRepository.ValidatePartialCloneHistory(DynamicCloneMode mode) => CliMutator.ValidatePartialCloneHistory(CliWorkingDirectory, mode);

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

    public void CreateBranchForPullRequestBranch(AuthenticationInfo auth) =>
        PullRequestBranchOperations.CreateBranchForPullRequestBranch(
            this,
            this.logger,
            remoteName => CliMutator.ListRemoteReferences(CliWorkingDirectory, remoteName, auth));
}
