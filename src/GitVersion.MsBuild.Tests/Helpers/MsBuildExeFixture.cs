using Buildalyzer;
using GitVersion.Helpers;
using GitVersion.Tests;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities.ProjectCreation;

namespace GitVersion.MsBuild.Tests.Helpers;

public class MsBuildExeFixture
{
    private readonly RepositoryFixtureBase fixture;
    private KeyValuePair<string, string?>[]? environmentVariables;

    public void WithEnv(params KeyValuePair<string, string?>[] envs) => this.environmentVariables = envs;

    public const string OutputTarget = "GitVersionOutput";

    private readonly AnalyzerManager manager = new();
    private readonly string projectPath;

    public MsBuildExeFixture(RepositoryFixtureBase fixture, string workingDirectory = "", string language = "C#")
    {
        var projectExtension = AssemblyInfoFileHelper.GetProjectExtension(language);
        this.fixture = fixture;
        this.projectPath = FileSystemHelper.Path.Combine(workingDirectory, $"app.{projectExtension}");

        var versionFile = FileSystemHelper.Path.Combine(workingDirectory, "gitversion.json");

        fixture.WriteVersionVariables(versionFile);
    }

    public MsBuildExeFixtureResult Execute()
    {
        using var output = new StringWriter();
        var binaryLogPath = Path.ChangeExtension(this.projectPath, ".binlog");

        // The MSBuild child process inherits the current process environment, so a build-agent
        // variable set by a concurrent MsBuildTaskFixture (e.g. TF_BUILD) would otherwise leak into
        // it and be wrongly detected. Entering the scope serializes against those fixtures and
        // resets the process environment so the child starts from a clean, non-CI baseline.
        using (MsBuildProcessEnvironment.Enter())
        {
            var startInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(this.projectPath))!,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("msbuild");
            startInfo.ArgumentList.Add(Path.GetFullPath(this.projectPath));
            startInfo.ArgumentList.Add("-restore");
            startInfo.ArgumentList.Add("-nologo");
            startInfo.ArgumentList.Add($"-target:{OutputTarget}");
            startInfo.ArgumentList.Add($"-bl:{Path.GetFullPath(binaryLogPath)};ProjectImports=None");
            if (this.environmentVariables != null)
            {
                foreach (var (key, value) in this.environmentVariables)
                {
                    if (value is null)
                    {
                        startInfo.Environment.Remove(key);
                    }
                    else
                    {
                        startInfo.Environment[key] = value;
                    }
                }
            }

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start MSBuild.");
            var standardOutput = process.StandardOutput.ReadToEndAsync();
            var standardError = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            Assert.That(process.ExitCode, Is.Zero, standardOutput.GetAwaiter().GetResult() + standardError.GetAwaiter().GetResult());
        }

        // Replay the binlog instead of using the pipe logger's incompatible MSBuild reflection.
        var results = this.manager.Analyze(binaryLogPath, [new MessageLogger(output)]);
        return new MsBuildExeFixtureResult(this.fixture)
        {
            ProjectPath = this.projectPath,
            Output = output.ToString(),
            MsBuild = results
        };
    }

    public void CreateTestProject(Action<ProjectCreator> extendProject)
    {
        var project = ProjectCreator.Templates.SdkCsproj(this.projectPath);
        extendProject(project);

        project.Save();
    }

    private sealed class MessageLogger(StringWriter output) : Microsoft.Build.Framework.ILogger
    {
        public LoggerVerbosity Verbosity { get; set; }
        public string? Parameters { get; set; }

        public void Initialize(IEventSource eventSource) => eventSource.MessageRaised += (_, e) => output.WriteLine(e.Message);

        public void Shutdown()
        {
            // The caller owns the writer, and this logger has no resources to release.
        }
    }
}
