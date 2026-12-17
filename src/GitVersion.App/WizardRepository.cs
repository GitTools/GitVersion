using GitVersion.Configuration;
using GitVersion.Git;
using Microsoft.Extensions.Logging.Abstractions;

namespace GitVersion;

// Calculation services cache their context. A fresh provider keeps previews
// independent and bypasses the normal output, telemetry and file-update pipeline.
internal sealed class WizardRepository(string directory)
{
    internal string[] Branches()
    {
        using var services = CreateServices();
        var repository = Open(services);
        return [.. repository.Branches.Where(branch => !branch.IsRemote && !branch.IsDetachedHead)
            .Select(branch => branch.Name.Friendly).Order(StringComparer.Ordinal)];
    }

    internal string Calculate(IGitVersionConfiguration candidate)
    {
        using var services = CreateServices(candidate);
        var repository = Open(services);
        var version = services.GetRequiredService<IGitVersionCalculateTool>().CalculateVersionVariables();
        return $"{repository.Head.Name.Friendly} at HEAD: {version.FullSemVer}";
    }

    private ServiceProvider CreateServices(IGitVersionConfiguration? candidate = null)
    {
        var services = new ServiceCollection();
        CliHost.RegisterGitVersionModules(services, []);
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(new Arguments { TargetPath = directory, NoNormalize = true, NoFetch = true, NoCache = true });
        if (candidate is not null)
        {
            services.AddSingleton(new Lazy<IGitVersionConfiguration>(() => candidate));
        }
        return services.BuildServiceProvider();
    }

    private static IGitRepository Open(IServiceProvider services)
    {
        var info = services.GetRequiredService<IGitRepositoryInfo>();
        var repository = services.GetRequiredService<IGitRepository>();
        repository.DiscoverRepository(info.GitRootPath ?? throw new WarningException("Select a local Git repository."));
        return repository;
    }
}
