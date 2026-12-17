using GitVersion.Configuration;
using GitVersion.Extensions;
using GitVersion.Git;
using GitVersion.OutputVariables;
using GitVersion.VersionCalculation.Caching;

namespace GitVersion.Lib;

/// <summary>Calculates GitVersion variables for a local working tree without launching Git or the CLI.</summary>
/// <remarks>Sha identifies the commit selected after applying ignore rules, which can be an ancestor of HEAD.
/// UncommittedChanges describes the working tree relative to the checked-out tip.</remarks>
public static class GitVersionCalculator
{
    /// <summary>Calculates the version starting from HEAD without fetching, normalizing or writing a cache.</summary>
    /// <param name="repositoryPath">An existing directory in a non-shallow working tree.</param>
    public static GitVersionVariables Calculate(string repositoryPath) => Calculate(repositoryPath, null);

    /// <summary>Calculates the version starting from HEAD using the specified configuration file.</summary>
    /// <param name="repositoryPath">An existing directory in a non-shallow working tree.</param>
    /// <param name="configPath">An absolute or repository-root-relative configuration file, or null for discovery.</param>
    public static GitVersionVariables Calculate(string repositoryPath, string? configPath) =>
        Calculate(new GitVersionOptions
        {
            WorkingDirectory = repositoryPath,
            ConfigurationInfo = { ConfigurationFile = configPath }
        });

    /// <summary>Calculates the version starting from local HEAD without modifying the supplied options.</summary>
    /// <remarks>Uses the working directory, configuration file, overrides and branch filtering.
    /// Fetching, normalization, disk caching and output generation are always disabled.</remarks>
    public static GitVersionVariables Calculate(GitVersionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var target = options.RepositoryInfo;
        if (!string.IsNullOrWhiteSpace(target.TargetUrl) || !string.IsNullOrWhiteSpace(target.ClonePath)
            || !string.IsNullOrWhiteSpace(target.TargetBranch) || !string.IsNullOrWhiteSpace(target.CommitId))
        {
            throw new ArgumentException("Only local HEAD is supported. Set WorkingDirectory and leave repository selectors unset.", nameof(options));
        }

        var repositoryPath = options.WorkingDirectory;
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        var path = Path.GetFullPath(repositoryPath);
        if (!Directory.Exists(path))
        {
            throw new DirectoryNotFoundException($"Directory '{path}' does not exist.");
        }

        try
        {
            return CalculateLocal(path, options);
        }
        catch (GitObjectStoreException exception)
        {
            throw new GitVersionException(exception.Message, exception);
        }
    }

    private static GitVersionVariables CalculateLocal(string repositoryPath, GitVersionOptions input)
    {
        var root = GitRepositoryLayout.TryDiscover(repositoryPath)?.WorkingDirectory
            ?? throw new ArgumentException($"No Git working tree found at '{repositoryPath}'.", nameof(repositoryPath));
        var options = new GitVersionOptions
        {
            WorkingDirectory = root,
            ConfigurationInfo = { OverrideConfiguration = input.ConfigurationInfo.OverrideConfiguration },
            Settings =
            {
                NoCache = true,
                NoFetch = true,
                NoNormalize = true,
                OnlyTrackedBranches = input.Settings.OnlyTrackedBranches,
                AllowShallow = input.Settings.AllowShallow
            }
        };
        if (input.ConfigurationInfo.ConfigurationFile is { } configPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
            options.ConfigurationInfo.RequiredConfigurationFile = Path.GetFullPath(configPath, root);
        }

        // Repository sessions and the lazy version context are singletons within one calculation.
        using var provider = CreateProvider(options);
        var repository = provider.GetRequiredService<IGitRepository>();
        repository.DiscoverRepository(root);
        if (repository.IsShallow && !options.Settings.AllowShallow)
        {
            throw new InvalidOperationException("GitVersion requires full history. The repository is shallow.");
        }

        return provider.GetRequiredService<IGitVersionCalculateTool>().CalculateVersionVariables();
    }

    private static ServiceProvider CreateProvider(GitVersionOptions options)
    {
        var services = new ServiceCollection();
        services.AddModule(new GitVersionCoreModule());
        services.AddModule(new GitVersionConfigurationModule());
        services.AddModule(new GitVersionManagedGitModule());
        services.AddSingleton(Options.Create(options));
        services.AddSingleton(BranchResolver.Head);
        services.Replace(ServiceDescriptor.Singleton<IGitCliExecutor, DisabledGitCli>());
        services.Replace(ServiceDescriptor.Singleton<IGitVersionCacheProvider, DisabledCache>());
        services.RemoveAll<ILoggerFactory>();
        services.RemoveAll(typeof(ILogger<>));
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        return services.BuildServiceProvider();
    }

    // Avoid constructing the disk cache and its CLI output serializer.
    private sealed class DisabledCache : IGitVersionCacheProvider
    {
        public GitVersionVariables? LoadVersionVariablesFromDiskCache() => null;

        public void WriteVariablesToDiskCache(GitVersionVariables versionVariables) =>
            throw new InvalidOperationException("Local calculation cannot write the disk cache.");
    }

    private sealed class DisabledGitCli : IGitCliExecutor
    {
        GitCliResult IGitCliExecutor.Execute(string? workingDirectory, IReadOnlyList<string> arguments) => // NOSONAR S2325, S1172: IGitCliExecutor requires an instance method and both parameters.
            throw new InvalidOperationException("Local calculation cannot invoke the Git CLI.");
    }
}
