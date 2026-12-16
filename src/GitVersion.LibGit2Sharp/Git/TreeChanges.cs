namespace GitVersion.Git;

internal sealed class TreeChanges(LibGit2Sharp.TreeChanges innerTreeChanges) : ITreeChanges
{
    public IReadOnlyList<string> Paths { get; } =
        [.. (innerTreeChanges ?? throw new ArgumentNullException(nameof(innerTreeChanges))).Select(element => element.Path)];
}
