using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using GitVersion.MsBuild.Tasks;
using GitVersion.MsBuild.Tests.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GitVersion.MsBuild.Tests;

[TestFixture]
public class DeduplicationTests
{
    private string spyDirectory = null!;
    private string spyDllPath = null!;
    private string msbuildDir = null!;
    private string msbuildAssemblyPath = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        this.msbuildDir = Path.Combine(TestContext.CurrentContext.TestDirectory, "msbuild");
        this.msbuildAssemblyPath = typeof(GitVersionTaskBase).Assembly.Location;

        this.spyDirectory = Path.Combine(Path.GetTempPath(), $"gv-msbuild-spy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(this.spyDirectory);
        this.spyDllPath = Path.Combine(this.spyDirectory, "GitVersionSpy.dll");

        CompileSpyExecutable(this.spyDllPath);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(this.spyDirectory))
        {
            Directory.Delete(this.spyDirectory, recursive: true);
        }
    }

    [Test]
    public void MultiProjectAndMultiTargetParallelBuildRunsGitVersionOnce()
    {
        using var workspace = new TestWorkspace();
        workspace.InitFakeGitRepo();

        var projA = workspace.CreateProject("ProjA", targetFrameworks: "net10.0;net11.0");
        var projB = workspace.CreateProject("ProjB", targetFramework: "net10.0");
        var projC = workspace.CreateProject("ProjC", targetFramework: "net11.0");
        var driver = workspace.CreateSolutionDriver(projA, projB, projC);

        var result = RunDotnetMsBuild(driver, workspace.LogDirectory);

        result.ExitCode.ShouldBe(0, result.Output);

        var invocations = workspace.ReadInvocations();
        invocations.Count.ShouldBe(1, $"Expected exactly 1 GitVersion invocation, got {invocations.Count}:\n{string.Join('\n', invocations)}\nBuild output:\n{result.Output}");
        invocations[0].WorkingDirectory.ShouldBe(NormalizeDir(workspace.RootDirectory));
        invocations[0].ProcessCurrentDirectory.ShouldBe(NormalizeDir(workspace.RootDirectory));

        var cacheDir = Path.Combine(workspace.RootDirectory, ".git", "gitversion_cache");
        Directory.Exists(cacheDir).ShouldBeFalse($"Expected no shared cache dir in default mode, but '{cacheDir}' was created");
        File.Exists(Path.Combine(Path.GetDirectoryName(projA)!, "obj", "gitversion.json")).ShouldBeFalse();

        result.Output.ShouldContain("ProjA|net10.0|1.0.0-root.1");
        result.Output.ShouldContain("ProjA|net11.0|1.0.0-root.1");
        result.Output.ShouldContain("ProjB|net10.0|1.0.0-root.1");
        result.Output.ShouldContain("ProjC|net11.0|1.0.0-root.1");
    }

    [Test]
    public void InMemoryOutputPreservesSpecialMsBuildCharactersAndIgnoresConsoleWarnings()
    {
        using var workspace = new TestWorkspace();
        workspace.InitFakeGitRepo();

        var projA = workspace.CreateProject("ProjA", targetFramework: "net10.0");
        var projB = workspace.CreateProject("ProjB", targetFramework: "net11.0");
        var driver = workspace.CreateSolutionDriver(projA, projB);

        var env = new Dictionary<string, string?>
        {
            ["GV_SPY_SPECIAL_CHARS"] = "1"
        };

        var result = RunDotnetMsBuild(driver, workspace.LogDirectory, env);

        result.ExitCode.ShouldBe(0, result.Output);

        var invocations = workspace.ReadInvocations();
        invocations.Count.ShouldBe(1, $"Expected 1 invocation, got {invocations.Count}");
        result.Output.ShouldContain("ProjA|net10.0|1.0.0-root.1|feature/a;b(c)$d");
        result.Output.ShouldContain("ProjB|net11.0|1.0.0-root.1|feature/a;b(c)$d");
    }

    [Test]
    public void PerProjectGitVersionConfigDoesNotCollideWithRepoRoot()
    {
        using var workspace = new TestWorkspace();
        workspace.InitFakeGitRepo();

        var projA = workspace.CreateProject("ProjA", targetFramework: "net10.0");
        var projB = workspace.CreateProject("ProjB", targetFramework: "net10.0");
        var projC = workspace.CreateProject("ProjC", targetFrameworks: "net10.0;net11.0");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(projC)!, "GitVersion.yml"), "mode: ContinuousDelivery\n");

        var driver = workspace.CreateSolutionDriver(projA, projB, projC);

        var result = RunDotnetMsBuild(driver, workspace.LogDirectory);

        result.ExitCode.ShouldBe(0, result.Output);

        var invocations = workspace.ReadInvocations();
        invocations.Count.ShouldBe(2, $"Expected 2 invocations (repo root + ProjC), got {invocations.Count}:\n{string.Join('\n', invocations)}");

        var workingDirs = invocations.Select(i => i.WorkingDirectory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        workingDirs.ShouldContain(NormalizeDir(workspace.RootDirectory));
        workingDirs.ShouldContain(NormalizeDir(Path.GetDirectoryName(projC)!));

        result.Output.ShouldContain("ProjA|net10.0|1.0.0-root.1");
        result.Output.ShouldContain("ProjB|net10.0|1.0.0-root.1");
        result.Output.ShouldContain("ProjC|net10.0|2.0.0-local.1");
        result.Output.ShouldContain("ProjC|net11.0|2.0.0-local.1");
    }

    [Test]
    public void DistinctToolArgumentsDoNotCollide()
    {
        using var workspace = new TestWorkspace();
        workspace.InitFakeGitRepo();

        var projA = workspace.CreateProject("ProjA", targetFramework: "net10.0");
        var projB = workspace.CreateProject("ProjB", targetFramework: "net10.0", extraProperties: "<GitVersion_NoFetchEnabled>true</GitVersion_NoFetchEnabled>");
        var projC = workspace.CreateProject("ProjC", targetFramework: "net10.0", extraProperties: "<GitVersion_NoFetchEnabled>true</GitVersion_NoFetchEnabled>");
        var driver = workspace.CreateSolutionDriver(projA, projB, projC);

        var result = RunDotnetMsBuild(driver, workspace.LogDirectory);

        result.ExitCode.ShouldBe(0, result.Output);

        var invocations = workspace.ReadInvocations();
        invocations.Count.ShouldBe(2, $"Expected 2 invocations (default + --no-fetch), got {invocations.Count}:\n{string.Join('\n', invocations)}");

        result.Output.ShouldContain("ProjA|net10.0|1.0.0-root.1");
        result.Output.ShouldContain("ProjB|net10.0|1.0.0-nofetch.1");
        result.Output.ShouldContain("ProjC|net10.0|1.0.0-nofetch.1");
    }

    [Test]
    public void ExplicitCustomOutputFileIsRespectedRelativeToProjectDirectory()
    {
        using var workspace = new TestWorkspace();
        workspace.InitFakeGitRepo();

        var projA = workspace.CreateProject("ProjA", targetFramework: "net10.0", extraProperties: "<GitVersionOutputFile>custom/my-version.json</GitVersionOutputFile>");
        var driver = workspace.CreateSolutionDriver(projA);

        var result = RunDotnetMsBuild(driver, workspace.LogDirectory);

        result.ExitCode.ShouldBe(0, result.Output);

        var expectedFile = Path.Combine(Path.GetDirectoryName(projA)!, "custom", "my-version.json");
        File.Exists(expectedFile).ShouldBeTrue($"Expected custom output file at '{expectedFile}'");
        result.Output.ShouldContain("ProjA|net10.0|1.0.0-root.1");
    }

    [Test]
    public void OptOutViaGitVersionDeduplicateRunFalseRunsPerProjectAndTfm()
    {
        using var workspace = new TestWorkspace();
        workspace.InitFakeGitRepo();

        var projA = workspace.CreateProject("ProjA", targetFrameworks: "net10.0;net11.0", extraProperties: "<GitVersionDeduplicateRun>false</GitVersionDeduplicateRun>");
        var projB = workspace.CreateProject("ProjB", targetFramework: "net10.0", extraProperties: "<GitVersionDeduplicateRun>false</GitVersionDeduplicateRun>");
        var driver = workspace.CreateSolutionDriver(projA, projB);

        var result = RunDotnetMsBuild(driver, workspace.LogDirectory);

        result.ExitCode.ShouldBe(0, result.Output);

        var invocations = workspace.ReadInvocations();
        invocations.Count.ShouldBe(3, $"Expected 3 invocations when deduplication is disabled, got {invocations.Count}");
    }

    [Test]
    public void GitWorktreeWithDotGitFileDeduplicatesAcrossProjects()
    {
        using var workspace = new TestWorkspace();
        var worktreeGitDir = Path.Combine(workspace.RootDirectory, ".git-worktree-meta");
        Directory.CreateDirectory(worktreeGitDir);
        File.WriteAllText(Path.Combine(workspace.RootDirectory, ".git"), "gitdir: .git-worktree-meta\n");

        var projA = workspace.CreateProject("ProjA", targetFramework: "net10.0");
        var projB = workspace.CreateProject("ProjB", targetFramework: "net11.0");
        var driver = workspace.CreateSolutionDriver(projA, projB);

        var result = RunDotnetMsBuild(driver, workspace.LogDirectory);

        result.ExitCode.ShouldBe(0, result.Output);

        var invocations = workspace.ReadInvocations();
        invocations.Count.ShouldBe(1, $"Expected 1 invocation for git worktree, got {invocations.Count}");
        invocations[0].WorkingDirectory.ShouldBe(NormalizeDir(workspace.RootDirectory));
        invocations[0].ProcessCurrentDirectory.ShouldBe(NormalizeDir(workspace.RootDirectory));
        result.Output.ShouldContain("ProjA|net10.0|1.0.0-root.1");
        result.Output.ShouldContain("ProjB|net11.0|1.0.0-root.1");
    }

    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, false)]
    public void ToolDllPathDeterminesWorkingDirectory(bool relative, bool useExec)
    {
        using var workspace = new TestWorkspace();
        workspace.InitFakeGitRepo();
        var project = workspace.CreateProject("ProjA", targetFramework: "net10.0");
        var directory = Path.GetDirectoryName(project)!;
        var result = RunDotnetMsBuild(workspace.CreateSolutionDriver(project), workspace.LogDirectory,
            spyDll: relative ? Path.GetRelativePath(directory, this.spyDllPath) : this.spyDllPath, useExec: useExec);

        result.ExitCode.ShouldBe(0, result.Output);
        workspace.ReadInvocations().Single().ProcessCurrentDirectory.ShouldBe(NormalizeDir(relative ? directory : workspace.RootDirectory));
    }

    [TestCase("missing")]
    [TestCase("blank")]
    public void SharedCalculationRejectsMissingOrBlankOutput(string mode)
    {
        using var workspace = new TestWorkspace();
        workspace.InitFakeGitRepo();
        var project = workspace.CreateProject("ProjA", targetFramework: "net10.0");
        var obj = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(project)!, "obj"));
        File.WriteAllText(Path.Combine(obj.FullName, "gitversion.json"), """{"FullSemVer":"1.0.0-stale"}""");
        var result = RunDotnetMsBuild(workspace.CreateSolutionDriver(project), workspace.LogDirectory,
            new() { ["GV_SPY_EMPTY_OUTPUT"] = mode });

        result.ExitCode.ShouldNotBe(0);
        result.Output.ShouldContain("GitVersion shared calculation produced no version JSON");
    }

    [Test]
    public void RelativeConfigArgumentFallsBackToProjectDirectory()
    {
        using var workspace = new TestWorkspace();
        workspace.InitFakeGitRepo();

        var projA = workspace.CreateProject("ProjA", targetFramework: "net10.0");
        var projB = workspace.CreateProject("ProjB", targetFramework: "net10.0", extraProperties: "<GitVersion_CommandLineArguments>-c=custom.yml</GitVersion_CommandLineArguments>");
        var driver = workspace.CreateSolutionDriver(projA, projB);

        var result = RunDotnetMsBuild(driver, workspace.LogDirectory);

        result.ExitCode.ShouldBe(0, result.Output);

        var invocations = workspace.ReadInvocations();
        invocations.Count.ShouldBe(2, $"Expected 2 invocations (repo root + ProjB with -c=custom.yml), got {invocations.Count}");

        var projectDir = NormalizeDir(Path.GetDirectoryName(projB)!);
        var root = NormalizeDir(workspace.RootDirectory);
        invocations.ShouldContain(i => i.WorkingDirectory == root && i.ProcessCurrentDirectory == root);
        invocations.ShouldContain(i => i.WorkingDirectory == projectDir && i.ProcessCurrentDirectory == projectDir
            && i.RawArgs.Contains("-c=custom.yml", StringComparison.Ordinal));
    }

    [Test]
    public void WriteVersionInfoToBuildLogRunsOnceAcrossMultiProjectBuildInAzurePipelines()
    {
        using var workspace = new TestWorkspace();
        workspace.InitFakeGitRepo();

        var projA = workspace.CreateProject("ProjA", targetFrameworks: "net10.0;net11.0", writeVersionInfoToBuildLog: true);
        var projB = workspace.CreateProject("ProjB", targetFramework: "net10.0", writeVersionInfoToBuildLog: true);
        var driver = workspace.CreateSolutionDriver([projA, projB], "ReportVersionWithLog");

        var env = new Dictionary<string, string?>
        {
            ["TF_BUILD"] = "True",
            ["BUILD_BUILDNUMBER"] = "2026.1.1"
        };

        var result = RunDotnetMsBuild(driver, workspace.LogDirectory, env);

        result.ExitCode.ShouldBe(0, result.Output);

        var marker = "##vso[task.setvariable variable=GitVersion_FullSemVer]1.0.0-root.1";
        var occurrences = result.Output.AsSpan().Count(marker.AsSpan());
        occurrences.ShouldBe(1, $"Expected '{marker}' once in build log, found {occurrences}.\nOutput:\n{result.Output}");
    }

    private (int ExitCode, string Output) RunDotnetMsBuild(string projectPath, string logDir,
        Dictionary<string, string?>? extraEnv = null, string? spyDll = null, bool useExec = true)
    {
        var dotnet = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(typeof(object).Assembly.Location)!,
            "..", "..", "..",
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));

        using (MsBuildProcessEnvironment.Enter())
        {
            var psi = new ProcessStartInfo(dotnet, $"msbuild \"{projectPath}\" -m -nr:false -nologo -v:normal")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            psi.Environment["GV_SPY_LOG_DIR"] = logDir;
            psi.Environment["GV_TEST_MSBUILD_DIR"] = this.msbuildDir;
            psi.Environment["GV_TEST_ASSEMBLY_FILE"] = this.msbuildAssemblyPath;
            var hostArgs = useExec ? "exec --roll-forward Major " : "";
            psi.Environment["GV_TEST_SPY_EXE"] = $"\"{dotnet}\" {hostArgs}\"{spyDll ?? this.spyDllPath}\"";

            if (extraEnv != null)
            {
                foreach (var (key, value) in extraEnv)
                {
                    if (value is null)
                    {
                        psi.Environment.Remove(key);
                    }
                    else
                    {
                        psi.Environment[key] = value;
                    }
                }
            }

            using var process = Process.Start(psi)!;
            var stderrTask = process.StandardError.ReadToEndAsync();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit((int)TimeSpan.FromMinutes(2).TotalMilliseconds))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail($"dotnet msbuild timed out after 2 minutes for '{projectPath}'.");
            }

            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();
            return (process.ExitCode, stdout + "\n" + stderr);
        }
    }

    private static string NormalizeDir(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsMacOS() && full.StartsWith("/private/", StringComparison.Ordinal))
        {
            var unprefixed = full["/private".Length..];
            if (Directory.Exists(unprefixed))
            {
                return unprefixed;
            }
        }

        return full;
    }

    private static void CompileSpyExecutable(string outputPath)
    {
        const string source = """"
            using System;
            using System.IO;

            internal static class Program
            {
                public static int Main(string[] args)
                {
                    var workingDir = args.Length > 0 ? args[0] : string.Empty;
                    var outputIndex = Array.IndexOf(args, "--output-file");
                    var outputFile = outputIndex >= 0 ? args[outputIndex + 1] : null;
                    var hasNoFetch = Array.IndexOf(args, "--no-fetch") >= 0;

                    var logDir = Environment.GetEnvironmentVariable("GV_SPY_LOG_DIR");
                    if (!string.IsNullOrEmpty(logDir))
                    {
                        Directory.CreateDirectory(logDir);
                        var logFile = Path.Combine(logDir, $"{Guid.NewGuid():N}.log");
                        File.WriteAllText(logFile, workingDir + "\n" + Environment.CurrentDirectory + "\n" + string.Join(" ", args));
                    }

                    var hasLocalConfig = !string.IsNullOrEmpty(workingDir) && File.Exists(Path.Combine(workingDir, "GitVersion.yml"));
                    var fullSemVer = hasLocalConfig
                        ? "2.0.0-local.1"
                        : hasNoFetch
                            ? "1.0.0-nofetch.1"
                            : "1.0.0-root.1";
                    var major = hasLocalConfig ? 2 : 1;
                    var specialChars = Environment.GetEnvironmentVariable("GV_SPY_SPECIAL_CHARS") == "1";
                    var branchName = specialChars ? "feature/a;b(c)$d" : "main";

                    var json = $$"""
                        {
                          "Major": {{major}},
                          "Minor": 0,
                          "Patch": 0,
                          "PreReleaseLabel": "{{(hasLocalConfig ? "local" : hasNoFetch ? "nofetch" : "root")}}",
                          "PreReleaseLabelWithDash": "-{{(hasLocalConfig ? "local" : hasNoFetch ? "nofetch" : "root")}}",
                          "PreReleaseLabelName": "{{(hasLocalConfig ? "local" : hasNoFetch ? "nofetch" : "root")}}",
                          "PreReleaseLabelNameWithDash": "-{{(hasLocalConfig ? "local" : hasNoFetch ? "nofetch" : "root")}}",
                          "PreReleaseNumber": 1,
                          "WeightedPreReleaseNumber": 1,
                          "BuildMetaData": null,
                          "FullBuildMetaData": "Branch.main.Sha.0123456789abcdef0123456789abcdef01234567",
                          "MajorMinorPatch": "{{major}}.0.0",
                          "SemVer": "{{fullSemVer}}",
                          "AssemblySemVer": "{{major}}.0.0.0",
                          "AssemblySemFileVer": "{{major}}.0.0.0",
                          "FullSemVer": "{{fullSemVer}}",
                          "InformationalVersion": "{{fullSemVer}}+Branch.main.Sha.0123456789abcdef0123456789abcdef01234567",
                          "BranchName": "{{branchName}}",
                          "EscapedBranchName": "main",
                          "Sha": "0123456789abcdef0123456789abcdef01234567",
                          "ShortSha": "0123456",
                          "VersionSourceSha": "0123456789abcdef0123456789abcdef01234567",
                          "VersionSourceSemVer": "{{major}}.0.0",
                          "VersionSourceIncrement": "None",
                          "VersionSourceDistance": 1,
                          "CommitDate": "2026-01-01",
                          "CustomVersion": null,
                          "UncommittedChanges": 0
                        }
                        """;

                    if (specialChars)
                    {
                        Console.WriteLine("WARN [12/03/26 18:00:00:00] Simulated stdout warning with {braces}");
                        Console.Error.WriteLine("WARN [12/03/26 18:00:00:00] Simulated stderr warning with {braces}");
                    }

                    if (!string.IsNullOrEmpty(outputFile))
                    {
                        var dir = Path.GetDirectoryName(outputFile);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            Directory.CreateDirectory(dir);
                        }

                        var mode = Environment.GetEnvironmentVariable("GV_SPY_EMPTY_OUTPUT");
                        if (mode != "missing") File.WriteAllText(outputFile, mode == "blank" ? "  " : json);
                    }

                    return 0;
                }
            }
            """";

        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Console.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.IO.FileSystem.dll")),
            MetadataReference.CreateFromFile(Assembly.Load("netstandard").Location)
        };

        var compilation = CSharpCompilation.Create(
            "GitVersionSpy",
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication));

        var emitResult = compilation.Emit(outputPath);
        emitResult.Success.ShouldBeTrue(string.Join("\n", emitResult.Diagnostics.Select(d => d.ToString())));

        var runtimeConfigPath = Path.ChangeExtension(outputPath, ".runtimeconfig.json");
        var version = System.Environment.Version;
        var runtimeConfig = new
        {
            runtimeOptions = new
            {
                tfm = $"net{version.Major}.{version.Minor}",
                rollForward = "Major",
                framework = new
                {
                    name = "Microsoft.NETCore.App",
                    version = $"{version.Major}.{version.Minor}.0"
                }
            }
        };
        File.WriteAllText(runtimeConfigPath, JsonSerializer.Serialize(runtimeConfig));
    }

    private sealed record SpyInvocation(string WorkingDirectory, string ProcessCurrentDirectory, string RawArgs)
    {
        public override string ToString() => $"{WorkingDirectory} (cwd={ProcessCurrentDirectory}) :: {RawArgs}";
    }

    private sealed class TestWorkspace : IDisposable
    {
        public string RootDirectory { get; }
        public string LogDirectory { get; }

        public TestWorkspace()
        {
            RootDirectory = Path.Combine(Path.GetTempPath(), $"gv-dedup-test-{Guid.NewGuid():N}");
            LogDirectory = Path.Combine(RootDirectory, ".spy-logs");
            Directory.CreateDirectory(RootDirectory);
            Directory.CreateDirectory(LogDirectory);
        }

        public void InitFakeGitRepo()
        {
            var dotGit = Path.Combine(RootDirectory, ".git");
            Directory.CreateDirectory(dotGit);
            File.WriteAllText(Path.Combine(dotGit, "HEAD"), "ref: refs/heads/main\n");
        }

        public string CreateProject(
            string name,
            string? targetFramework = null,
            string? targetFrameworks = null,
            string extraProperties = "",
            bool writeVersionInfoToBuildLog = false)
        {
            var projDir = Path.Combine(RootDirectory, "src", name);
            Directory.CreateDirectory(projDir);
            var projPath = Path.Combine(projDir, $"{name}.csproj");

            var tfmXml = targetFrameworks is not null
                ? $"<TargetFrameworks>{targetFrameworks}</TargetFrameworks>"
                : $"<TargetFramework>{targetFramework ?? "net10.0"}</TargetFramework>";

            var isMultiTarget = targetFrameworks is not null;
            var targetsXml = isMultiTarget
                ? $"""
                    <Target Name="ReportVersion">
                        <ItemGroup>
                            <_Tfms Include="$(TargetFrameworks)" />
                        </ItemGroup>
                        <MSBuild Projects="$(MSBuildProjectFullPath)"
                                 Targets="ReportVersionInner"
                                 BuildInParallel="true"
                                 Properties="TargetFramework=%(_Tfms.Identity)" />
                    </Target>
                    <Target Name="ReportVersionWithLog">
                        <ItemGroup>
                            <_Tfms Include="$(TargetFrameworks)" />
                        </ItemGroup>
                        <MSBuild Projects="$(MSBuildProjectFullPath)"
                                 Targets="ReportVersionWithLogInner"
                                 BuildInParallel="true"
                                 Properties="TargetFramework=%(_Tfms.Identity)" />
                    </Target>
                    <Target Name="ReportVersionInner" DependsOnTargets="GetVersion">
                        <Message Importance="High" Text="{name}|$(TargetFramework)|$(GitVersion_FullSemVer)|$(GitVersion_BranchName)" />
                    </Target>
                    <Target Name="ReportVersionWithLogInner" DependsOnTargets="GetVersion;WriteVersionInfoToBuildLog">
                        <Message Importance="High" Text="{name}|$(TargetFramework)|$(GitVersion_FullSemVer)|$(GitVersion_BranchName)" />
                    </Target>
                  """
                : $"""
                    <Target Name="ReportVersion" DependsOnTargets="GetVersion">
                        <Message Importance="High" Text="{name}|$(TargetFramework)|$(GitVersion_FullSemVer)|$(GitVersion_BranchName)" />
                    </Target>
                    <Target Name="ReportVersionWithLog" DependsOnTargets="GetVersion;WriteVersionInfoToBuildLog">
                        <Message Importance="High" Text="{name}|$(TargetFramework)|$(GitVersion_FullSemVer)|$(GitVersion_BranchName)" />
                    </Target>
                  """;

            var content = $"""
                <Project>
                    <PropertyGroup>
                        <BaseIntermediateOutputPath>obj\</BaseIntermediateOutputPath>
                        <GitVersionFileExe>$(GV_TEST_SPY_EXE)</GitVersionFileExe>
                        <GitVersionAssemblyFile>$(GV_TEST_ASSEMBLY_FILE)</GitVersionAssemblyFile>
                        <WriteVersionInfoToBuildLog>{(writeVersionInfoToBuildLog ? "true" : "false")}</WriteVersionInfoToBuildLog>
                        <UpdateAssemblyInfo>false</UpdateAssemblyInfo>
                        <GenerateGitVersionInformation>false</GenerateGitVersionInformation>
                        {tfmXml}
                    </PropertyGroup>
                    <Import Project="$(GV_TEST_MSBUILD_DIR)\GitVersion.MsBuild.props" />
                    <PropertyGroup>{extraProperties}</PropertyGroup>
                    <Import Project="$(GV_TEST_MSBUILD_DIR)\GitVersion.MsBuild.targets" />
                    {targetsXml}
                </Project>
                """;

            File.WriteAllText(projPath, content);
            return projPath;
        }

        public string CreateSolutionDriver(params string[] projects) => CreateSolutionDriver(projects, "ReportVersion");

        public string CreateSolutionDriver(string[] projects, string target)
        {
            var driverPath = Path.Combine(RootDirectory, "SolutionDriver.proj");
            var items = string.Join("\n        ", projects.Select((p, idx) =>
                $"<ProjectToBuild Include=\"{System.Security.SecurityElement.Escape(p)}\" AdditionalProperties=\"Configuration={(idx % 2 == 0 ? "Debug" : "Release")};Platform=AnyCPU\" />"));

            var content = $"""
                <Project>
                    <ItemGroup>
                        {items}
                    </ItemGroup>
                    <Target Name="BuildAll">
                        <MSBuild Projects="@(ProjectToBuild)"
                                 Targets="{target}"
                                 BuildInParallel="true" />
                    </Target>
                </Project>
                """;

            File.WriteAllText(driverPath, content);
            return driverPath;
        }

        public List<SpyInvocation> ReadInvocations()
        {
            if (!Directory.Exists(LogDirectory))
            {
                return [];
            }

            return
            [
                .. Directory.GetFiles(LogDirectory, "*.log")
                    .Select(file =>
                    {
                        var lines = File.ReadAllLines(file);
                        return new SpyInvocation(
                            lines.Length > 0 ? NormalizeDir(lines[0]) : string.Empty,
                            lines.Length > 1 ? NormalizeDir(lines[1]) : string.Empty,
                            lines.Length > 2 ? lines[2] : string.Empty);
                    })
            ];
        }

        public void Dispose()
        {
            if (Directory.Exists(RootDirectory))
            {
                Directory.Delete(RootDirectory, recursive: true);
            }
        }
    }
}
