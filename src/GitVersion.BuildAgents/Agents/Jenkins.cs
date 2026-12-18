using System.IO.Abstractions;
using GitVersion.Extensions;
using GitVersion.OutputVariables;

namespace GitVersion.Agents;

internal class Jenkins : BuildAgentBase
{
    public const string EnvironmentVariableName = "JENKINS_URL";
    private string? file;
    protected override string EnvironmentVariable => EnvironmentVariableName;

    public Jenkins(IEnvironment environment, ILogger<Jenkins> logger, IFileSystem fileSystem) : base(environment, logger, fileSystem) => WithPropertyFile("gitversion.properties");

    public void WithPropertyFile(string propertiesFileName) => this.file = propertiesFileName;

    public override string SetBuildNumber(GitVersionVariables variables) => variables.FullSemVer;

    public override string[] SetOutputVariables(string name, string? value) =>
    [
        $"GitVersion_{name}={value}"
    ];

    public override string? GetCurrentBranch(bool usingDynamicRepos) => IsPipelineAsCode()
        ? this.environment.GetEnvironmentVariable("BRANCH_NAME")
        : this.environment.GetEnvironmentVariable("GIT_LOCAL_BRANCH") ?? this.environment.GetEnvironmentVariable("GIT_BRANCH");

    private bool IsPipelineAsCode() => !this.environment.GetEnvironmentVariable("BRANCH_NAME").IsNullOrEmpty();

    public override bool PreventFetch() => true; // NOSONAR: Polymorphic build-agent contract; Jenkins prevents fetching.

    /// <summary>
    /// When Jenkins uses pipeline-as-code, it creates two remotes: "origin" and "origin1".
    /// This should be cleaned up, so that normalizing the Git repo will not fail.
    /// </summary>
    /// <returns></returns>
    public override bool ShouldCleanUpRemotes() => IsPipelineAsCode();

    internal override void WriteIntegration(Action<string?> writer, Action<string?> protocol, GitVersionVariables variables, bool updateBuildNumber)
    {
        if (this.file is null)
        {
            return;
        }

        base.WriteIntegration(writer, protocol, variables, updateBuildNumber);
        writer($"Outputting variables to '{this.file}' ... ");
        this.fileSystem.File.WriteAllLines(this.file, SetOutputVariables(variables));
    }
}
