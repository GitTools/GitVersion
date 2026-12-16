using GitVersion.Configuration;
using GitVersion.Extensions;
using GitVersion.Git;
using GitVersion.OutputVariables;
using GitVersion.VersionCalculation.Caching;

namespace GitVersion.Lib;

/// <summary>Calculates GitVersion variables for a local working tree without launching Git or the CLI.</summary>
public static class GitVersionCalculator
{
    /// <summary>Calculates the version at HEAD without fetching, normalizing or writing a cache.</summary>
    /// <param name="repositoryPath">An existing directory in a non-shallow working tree.</param>
    /// <param name="configPath">An absolute or repository-root-relative configuration file, or null for discovery.</param>
    public static GitVersionVariables Calculate(string repositoryPath, string? configPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        var path = Path.GetFullPath(repositoryPath);
        if (!Directory.Exists(path))
        {
            throw new DirectoryNotFoundException($"Directory '{path}' does not exist.");
        }

        try
        {
            return CalculateLocal(path, configPath);
        }
        catch (GitObjectStoreException exception)
        {
            throw new GitVersionException(exception.Message, exception);
        }
    }

    private static GitVersionVariables CalculateLocal(string repositoryPath, string? configPath)
    {
        var root = GitRepositoryLayout.TryDiscover(repositoryPath)?.WorkingDirectory
            ?? throw new ArgumentException($"No Git working tree found at '{repositoryPath}'.", nameof(repositoryPath));
        var options = new GitVersionOptions
        {
            WorkingDirectory = root,
            Settings = { NoCache = true, NoFetch = true, NoNormalize = true }
        };
        if (configPath is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
            var file = Path.GetFullPath(configPath, root);
            if (!File.Exists(file))
            {
                throw new FileNotFoundException("GitVersion configuration file was not found.", file);
            }
            options.ConfigurationInfo.ConfigurationFile = file;
        }

        // Repository sessions and the lazy version context are singletons within one calculation.
        using var provider = CreateProvider(options);
        var repository = provider.GetRequiredService<IGitRepository>();
        repository.DiscoverRepository(root);
        if (repository.IsShallow)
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
        public GitCliResult Execute(string? workingDirectory, IReadOnlyList<string> arguments) =>
            throw new InvalidOperationException("Local calculation cannot invoke the Git CLI.");
    }
}
