namespace GitVersion.Configuration;

// Used when discovering topology before applying the caller's commit ignore rules.
internal sealed class EmptyIgnoreConfiguration : IIgnoreConfiguration
{
    public static EmptyIgnoreConfiguration Instance { get; } = new();

    private EmptyIgnoreConfiguration() { }

    public DateTimeOffset? Before => null;
    public IReadOnlySet<string> Branches { get; } = new HashSet<string>();
    public IReadOnlySet<string> Paths { get; } = new HashSet<string>();
    public IReadOnlySet<string> Shas { get; } = new HashSet<string>();
    public IReadOnlySet<string> Tags { get; } = new HashSet<string>();
    public bool IsEmpty => true;
}
