using System.Diagnostics;
using System.Text.Json.Nodes;
using GitVersion.App.Tests.Helpers;
using GitVersion.Git;
using GitVersion.Output.WixUpdater;
using GitVersion.OutputVariables;

namespace GitVersion.App.Tests;

[TestFixture]
[NonParallelizable]
public class SnapshotCommandTests
{
    private DirectoryInfo directory = null!;
    private string snapshot = null!;
    private string Input => Path.Combine(this.directory.FullName, "version.json");

    [OneTimeSetUp]
    public void CalculateSnapshot()
    {
        using var repository = new EmptyRepositoryFixture();
        repository.MakeATaggedCommit("1.2.3");
        var root = GitVersionHelper.ExecuteIn(repository.RepositoryPath, " --no-cache", false);
        var calculated = GitVersionHelper.ExecuteIn(repository.RepositoryPath, " calculate --no-cache --log-file console --verbosity Diagnostic", false);
        calculated.ExitCode.ShouldBe(0, calculated.Output);
        calculated.StandardOutput.ShouldBe(root.StandardOutput);
        this.snapshot = calculated.StandardOutput!;
        this.snapshot.ShouldEndWith(SysEnv.NewLine);
        VersionVariableSerializer.FromSnapshot(this.snapshot).FullSemVer.ShouldBe("1.2.3");
    }

    [SetUp]
    public void Setup()
    {
        this.directory = Directory.CreateTempSubdirectory("gitversion-output-");
        File.WriteAllText(Input, this.snapshot);
    }

    [TearDown]
    public void Cleanup() => this.directory.Delete(true);

    [Test]
    public async Task OutputDoesNotConstructGitOrCalculation()
    {
        var fixture = new ProgramFixture(this.directory.FullName);
        fixture.WithOverrides(services =>
        {
            services.AddSingleton<IGitRepository>(_ => throw new AssertionException("Git backend constructed"));
            services.AddSingleton<IGitRepositoryInfo>(_ => throw new AssertionException("Repository discovery constructed"));
            services.AddSingleton<IGitVersionCalculateTool>(_ => throw new AssertionException("Calculation constructed"));
            services.AddSingleton<IGitVersionExecutor>(_ => throw new AssertionException("Git executor constructed"));
        });
        var result = await fixture.Run("--show-variable", "FullSemVer", "output", "--input", Input);
        result.ExitCode.ShouldBe(0, result.Output);
        result.Output!.Trim().ShouldBe("1.2.3");
    }

    [TestCase("--input - --output dotenv", "GitVersion_FullSemVer='1.2.3'")]
    [TestCase("--format {Major}.{Minor}", "1.2")]
    public async Task PipeCalculationToOutputOutsideGit(string options, string expected)
    {
        using var repository = new EmptyRepositoryFixture();
        repository.MakeATaggedCommit("1.2.3");
        using var producer = Start(repository.RepositoryPath, "calculate --no-normalize --no-fetch");
        using var consumer = Start(this.directory.FullName, "output " + options);
        var payload = consumer.StandardOutput.ReadToEndAsync();
        var producerError = producer.StandardError.ReadToEndAsync();
        var consumerError = consumer.StandardError.ReadToEndAsync();
        await producer.StandardOutput.BaseStream.CopyToAsync(consumer.StandardInput.BaseStream);
        consumer.StandardInput.Close();
        await Task.WhenAll(producer.WaitForExitAsync(), consumer.WaitForExitAsync());
        producer.ExitCode.ShouldBe(0, await producerError);
        consumer.ExitCode.ShouldBe(0, await consumerError);
        (await payload).Trim().Split(SysEnv.NewLine).ShouldContain(expected);
    }

    private static Process Start(string directory, string command)
    {
        var dotnet = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!,
            "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        var start = new ProcessStartInfo(dotnet, ExecutableHelper.GetExecutableArgs(command))
        {
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.Environment["DO_NOT_TRACK"] = "1";
        start.Environment["TEAMCITY_VERSION"] = "8.0.0";
        return Process.Start(start)!;
    }

    [Test]
    public void InteractiveInputFailsWithGuidance() =>
        Should.Throw<WarningException>(() => SnapshotOutputExecutor.OpenStandardInput(false)).Message.ShouldContain("--input");

    [Test]
    public void OptionalProvenanceCanBeOmittedButAliasesMustAgree()
    {
        var document = JsonNode.Parse(this.snapshot)!.AsObject();
        foreach (var name in new[] { "SemVerSourceSemVer", "SemVerSourceSha", "SemVerSourceIncrement", "CommitCountSourceSha", "CommitCountSourceDistance" })
        {
            document.Remove(name);
        }
        var variables = VersionVariableSerializer.FromSnapshot(document.ToJsonString());
        variables.SemVerSourceSha.ShouldBeNull();
        variables.FullSemVer.ShouldBe("1.2.3");

        document["CommitCountSourceSha"] = "inconsistent";
        Should.Throw<JsonException>(() => VersionVariableSerializer.FromSnapshot(document.ToJsonString()));
    }

    [Test]
    public void BuildServerDoesNotDiscoverConfigurationAtGitRoot()
    {
        using var repository = new EmptyRepositoryFixture();
        File.WriteAllText(Path.Combine(repository.RepositoryPath, "GitVersion.yml"), "output: [");
        var nested = Directory.CreateDirectory(Path.Combine(repository.RepositoryPath, "nested"));
        var result = GitVersionHelper.ExecuteIn(nested.FullName, $" output --input \"{Input}\" --output buildserver", false,
            new KeyValuePair<string, string?>("TEAMCITY_VERSION", "8.0.0"));
        result.ExitCode.ShouldBe(0, result.Output);
        result.StandardOutput!.ShouldContain("##teamcity[buildNumber '1.2.3']");
    }

    [TestCase("version.json", false)]
    [TestCase("version.json", true)]
    [TestCase("-", false)]
    [TestCase("-", true)]
    public async Task InvalidUtf8CannotWriteFilesOrBuildCommands(string input, bool withBom)
    {
        var bytes = Encoding.UTF8.GetBytes(this.snapshot);
        var index = bytes.AsSpan().IndexOf("1.2.3"u8);
        index.ShouldBeGreaterThanOrEqualTo(0);
        bytes[index] = 0xff;
        var result = await RunWithBytes(input, withBom ? [.. Encoding.UTF8.Preamble, .. bytes] : bytes,
            "--output buildserver file --update-wix-version-file");

        result.ExitCode.ShouldBe(1, result.StandardError);
        result.StandardOutput.ShouldBeEmpty();
        result.StandardError.ShouldContain("UTF-8");
        this.directory.GetFiles().Length.ShouldBe(1);
    }

    [TestCase("version.json")]
    [TestCase("-")]
    public async Task Utf8BomIsAcceptedForBothSources(string input)
    {
        var result = await RunWithBytes(input, [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(this.snapshot)], "--show-variable FullSemVer");
        result.ExitCode.ShouldBe(0, result.StandardError);
        result.StandardOutput.Trim().ShouldBe("1.2.3");
    }

    private async Task<(int ExitCode, string StandardOutput, string StandardError)> RunWithBytes(string input, byte[] bytes, string options)
    {
        if (input != "-")
        {
            await File.WriteAllBytesAsync(Input, bytes);
        }
        using var process = Start(this.directory.FullName, $"output --input {input} {options}");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (input == "-")
        {
            await process.StandardInput.BaseStream.WriteAsync(bytes);
        }
        process.StandardInput.Close();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout, await stderr);
    }

    [TestCase("")]
    [TestCase("   ")]
    public void BlankOutputPathCannotEmitBuildCommands(string path)
    {
        var result = Execute($"--output buildserver file --output-file \"{path}\" --update-wix-version-file");
        result.ExitCode.ShouldBe(1, result.Output);
        result.StandardOutput.ShouldBeEmpty();
        result.StandardError!.ShouldContain("--output-file");
        this.directory.GetFiles().Length.ShouldBe(1);
    }

    [Test]
    public void InvalidInputCannotWriteFilesOrBuildCommands()
    {
        foreach (var json in new[] { "{", "{}", "[]", "null", this.snapshot + "{}",
                     this.snapshot.Insert(1, "\"Major\":1,"), this.snapshot.Insert(1, "\"major\":1,"),
                     this.snapshot.Replace("\"Major\": 1", "\"Major\": true"),
                     this.snapshot.Replace("\"Major\": 1", "\"Major\": \"1\""),
                     this.snapshot.Replace("\"Major\": 1", "\"Major\": null"),
                     this.snapshot.Replace("\"FullSemVer\": \"1.2.3\"", "\"FullSemVer\": {}") })
        {
            File.WriteAllText(Input, json);
            var result = Execute("--output buildserver file --output-file version.json --update-wix-version-file");
            result.ExitCode.ShouldBe(1, result.Output);
            result.StandardOutput.ShouldBeEmpty();
            File.ReadAllText(Input).ShouldBe(json);
            this.directory.GetFiles().Length.ShouldBe(1);
        }
    }

    [TestCase(null, "", true)]
    [TestCase("false", "", false)]
    [TestCase("true", "--override-config output.update-build-number=false", false)]
    [TestCase("false", "--override-config output.update-build-number=true", true)]
    public void BuildNumberUsesTargetConfigAndOverride(string? setting, string options, bool expected)
    {
        if (setting != null)
        {
            File.WriteAllText(Path.Combine(this.directory.FullName, ".GitVersion.yaml"), $"output:\n  update-build-number: {setting}");
        }
        var result = Execute("--output buildserver " + options);
        result.ExitCode.ShouldBe(0, result.Output);
        result.StandardOutput!.Contains("##teamcity[buildNumber '1.2.3']").ShouldBe(expected);
        result.StandardOutput.ShouldContain("##teamcity[setParameter");
        result.StandardOutput.ShouldNotContain("Set Output Variables");
    }

    [Test]
    public void ConfigurationIsLoadedOnlyWhenNeeded()
    {
        File.WriteAllText(Path.Combine(this.directory.FullName, "GitVersion.yml"), "output: [");
        File.WriteAllText(Path.Combine(this.directory.FullName, ".GitVersion.yaml"), "{}");
        Execute("").StandardOutput.ShouldBe(this.snapshot);
        foreach (var flags in new[] { "--config missing", "--config GitVersion.yml", "", "--override-config calculation.tag-prefix=v" })
        {
            var result = Execute("--output buildserver file " + flags);
            result.ExitCode.ShouldBe(1, result.Output);
            result.StandardOutput.ShouldBeEmpty();
            File.Exists(Path.Combine(this.directory.FullName, "GitVersion.json")).ShouldBeFalse();
        }
    }

    [Test]
    public async Task RelativePathsAndQuotedGlobsUseTheirRespectiveDirectories()
    {
        var target = this.directory.CreateSubdirectory("output");
        var project = Path.Combine(target.CreateSubdirectory("src").FullName, "app.csproj");
        await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Version>0.0.0</Version></PropertyGroup></Project>");
        await File.WriteAllTextAsync(Path.Combine(this.directory.FullName, "custom.yml"), "output:\n  assembly-informational-format: changed");
        using var process = Start(this.directory.FullName,
            "output --target-path ./output --config custom.yml --input version.json --output file --output-file version.json --update-project-files \"src/**/*.csproj\" --update-wix-version-file");
        // A file must win even when stdin contains invalid JSON.
        await process.StandardInput.WriteLineAsync("invalid");
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        process.ExitCode.ShouldBe(0, await errors);
        (await File.ReadAllTextAsync(Input)).ShouldBe(this.snapshot.TrimEnd());
        (await File.ReadAllTextAsync(project)).ShouldContain("<Version>1.2.3</Version>");
        File.Exists(Path.Combine(target.FullName, WixVersionFileUpdater.WixVersionFileName)).ShouldBeTrue();
    }

    [Test]
    public void UpdateAssemblyInfoUsesSnapshot()
    {
        var file = Path.Combine(this.directory.FullName, "AssemblyInfo.cs");
        File.WriteAllText(file, "[assembly: AssemblyVersion(\"0.0.0.0\")]");
        File.WriteAllText(file + ".bak", "existing backup");
        var result = Execute("--update-assembly-info AssemblyInfo.cs");
        File.ReadAllText(file + ".bak").ShouldBe("existing backup");
        result.ExitCode.ShouldBe(0, result.Output);
        var expected = VersionVariableSerializer.FromSnapshot(this.snapshot).AssemblySemVer;
        File.ReadAllText(file).ShouldContain($"AssemblyVersion(\"{expected}\")");
    }

    [TestCase("\r")]
    [TestCase("\n")]
    [TestCase("\r\n")]
    public void MultilineSnapshotCannotCreateEnvironmentRecords(string newline)
    {
        var document = JsonNode.Parse(this.snapshot)!.AsObject();
        var value = $"main{newline}OTHER=value";
        document["BranchName"] = value;
        File.WriteAllText(Input, document.ToJsonString());
        var environmentFile = Path.Combine(this.directory.FullName, "github.env");
        File.WriteAllText(environmentFile, "existing=value");

        var result = GitVersionHelper.ExecuteIn(this.directory.FullName,
            " output --input version.json --output buildserver file --update-wix-version-file", false,
            new("GITHUB_ACTIONS", "true"), new("GITHUB_ENV", environmentFile));

        result.ExitCode.ShouldBe(1, result.Output);
        result.StandardOutput.ShouldBeEmpty();
        result.StandardError!.ShouldContain("BranchName");
        File.ReadAllText(environmentFile).ShouldBe("existing=value");
        this.directory.GetFiles().Length.ShouldBe(2);
        Execute("--output dotenv").ExitCode.ShouldBe(1);
        JsonNode.Parse(Execute("--output json").StandardOutput!)!["BranchName"]!.GetValue<string>().ShouldBe(value);
    }

    [Test]
    public void FailedProjectUpdateRestoresOnlyItsOwnBackup()
    {
        var project = Path.Combine(this.directory.FullName, "app.csproj");
        const string original = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Version>0.0.0</Version></PropertyGroup></Project>";
        File.WriteAllText(project, original);
        File.WriteAllText(project + ".bak", "existing backup");
        File.WriteAllText(Path.Combine(this.directory.FullName, "broken.csproj"), "<");

        var result = Execute("--update-project-files app.csproj broken.csproj");

        result.ExitCode.ShouldBe(1, result.Output);
        File.ReadAllText(project).ShouldBe(original);
        File.ReadAllText(project + ".bak").ShouldBe("existing backup");
        this.directory.GetFiles("*.bak").Length.ShouldBe(1);
    }

    [Test]
    public async Task ConcurrentWritersPublishOneConsistentSnapshot()
    {
        using var repository = new EmptyRepositoryFixture();
        repository.MakeATaggedCommit("3.4.5");
        var target = repository.RepositoryPath;
        var projects = Enumerable.Range(0, 20).Select(i => Path.Combine(target, $"project{i}.csproj")).ToArray();
        foreach (var project in projects)
        {
            await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Version>0.0.0</Version></PropertyGroup></Project>");
        }

        var otherInput = Path.Combine(this.directory.FullName, "other.json");
        var other = JsonNode.Parse(this.snapshot)!.AsObject();
        other["SemVer"] = "2.3.4";
        await File.WriteAllTextAsync(otherInput, other.ToJsonString());

        const string updates = "--update-project-files --output file --update-wix-version-file";
        using var combined = Start(target, $"--no-fetch --no-normalize {updates}");
        using var first = Start(target, $"output --input \"{Input}\" {updates}");
        using var second = Start(target, $"output --input \"{otherInput}\" {updates}");
        await Task.WhenAll(WaitForWriter(combined), WaitForWriter(first), WaitForWriter(second));

        var json = await File.ReadAllTextAsync(Path.Combine(target, "GitVersion.json"));
        var version = VersionVariableSerializer.FromSnapshot(json).SemVer;
        foreach (var project in projects)
        {
            (await File.ReadAllTextAsync(project)).ShouldContain($"<Version>{version}</Version>");
        }
        (await File.ReadAllTextAsync(Path.Combine(target, WixVersionFileUpdater.WixVersionFileName))).ShouldContain($"<?define SemVer=\"{version}\"");
        Directory.GetFiles(target, "*.bak").ShouldBeEmpty();

        static async Task WaitForWriter(Process process)
        {
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            process.ExitCode.ShouldBe(0, await errors);
        }
    }

    [Test]
    public void InvalidFormatCannotEmitCommandsOrFiles()
    {
        var result = Execute("--output json file buildserver --format {Major}{Bogus}");
        result.ExitCode.ShouldBe(1);
        result.StandardOutput.ShouldBeEmpty();
        this.directory.GetFiles().Length.ShouldBe(1);
    }

    [Test]
    public void WriteFailureReturnsOne()
    {
        var result = Execute("--output file --output-file .");
        result.ExitCode.ShouldBe(1);
        result.StandardError.ShouldNotBeNullOrEmpty();
    }

    private ExecutionResults Execute(string arguments) =>
        GitVersionHelper.ExecuteIn(this.directory.FullName, " output --input version.json " + arguments, false,
            new KeyValuePair<string, string?>("TEAMCITY_VERSION", "8.0.0"));
}
