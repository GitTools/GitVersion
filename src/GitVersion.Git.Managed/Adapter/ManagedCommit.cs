using GitVersion.Helpers;

namespace GitVersion.Git;

internal sealed class ManagedCommit : ICommit
{
    private static readonly LambdaEqualityHelper<ICommit> equalityHelper = new(x => x.Id);
    private static readonly LambdaKeyComparer<ICommit, string> comparerHelper = new(x => x.Sha);

    private readonly ManagedRepositorySession session;
    private readonly IReadOnlyList<GitObjectId> parentIds;
    private readonly Lazy<IReadOnlyList<ICommit>> parentsLazy;

    internal ManagedCommit(GitObjectId id, IReadOnlyList<GitObjectId> parents, ManagedRepositorySession session)
    {
        ObjectId = id;
        this.parentIds = parents;
        this.session = session;
        this.parentsLazy = new(() => [.. parents.Select(session.TryGetWalkCommit).OfType<ICommit>()]);
        Id = new ManagedObjectId(id);
        Sha = Id.Sha;
    }

    // Graph timestamps omit the original UTC offset. Load the object for When,
    // message and tree access, but keep ID and parent traversal metadata-only.
    private GitCommit InnerCommit => field ??= this.session.Walker.TryLoadCommit(ObjectId)
        ?? throw new GitObjectStoreException($"Commit '{ObjectId}' was not found.") { ObjectNotFound = true };

    internal GitObjectId ObjectId { get; }
    internal GitObjectId TreeId => InnerCommit.Tree;
    internal GitObjectId? FirstParentId => this.parentIds.Count > 0 ? this.parentIds[0] : null;

    public IReadOnlyList<ICommit> Parents => this.parentsLazy.Value;
    public IObjectId Id { get; }
    public string Sha { get; }
    public DateTimeOffset When => InnerCommit.CommitterWhen;
    public string Message => InnerCommit.Message;
    public bool IsMergeCommit => Parents.Count >= 2;
    public IReadOnlyList<string> DiffPaths => this.session.GetDiffPaths(this);

    public int CompareTo(ICommit? other) => comparerHelper.Compare(this, other);
    public bool Equals(ICommit? other) => equalityHelper.Equals(this, other);
    public override bool Equals(object? obj) => Equals(obj as ICommit);
    public override int GetHashCode() => equalityHelper.GetHashCode(this);
    public override string ToString() => $"'{Id.ToString(7)}' - {MessageShort}";

    private string MessageShort
    {
        get
        {
            var message = InnerCommit.Message;
            var lineEnd = message.IndexOf('\n');
            return (lineEnd < 0 ? message : message[..lineEnd]).TrimEnd('\r');
        }
    }
}
