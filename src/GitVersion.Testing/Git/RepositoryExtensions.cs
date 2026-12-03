using GitVersion.Git;

using LibGit2Sharp;

namespace GitVersion.Testing;

public static class RepositoryExtensions
{
    public static IGitRepository ToGitRepository(this IRepository repository)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory, NullLoggerFactory>();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        new GitVersionManagedGitModule().RegisterTypes(services);
        var result = services.BuildServiceProvider().GetRequiredService<IGitRepository>();
        result.DiscoverRepository(repository.Info.WorkingDirectory ?? repository.Info.Path);
        return result;
    }
}
