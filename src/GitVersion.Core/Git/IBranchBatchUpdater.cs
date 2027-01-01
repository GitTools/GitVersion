namespace GitVersion.Git;

/// <summary>Implemented by repositories that can create and move many local branches in one operation.</summary>
internal interface IBranchBatchUpdater
{
    /// <summary>Applies all <paramref name="updates"/>, or returns <see langword="false"/> when they have to be applied one by one.</summary>
    bool TryUpdateBranches(IReadOnlyCollection<BranchUpdate> updates);
}

/// <summary>Points a local branch at <paramref name="Source"/>, and makes it track that reference when it is new.</summary>
internal sealed record BranchUpdate(string BranchName, IReference Source, bool IsNew);
