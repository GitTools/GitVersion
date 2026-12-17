using System.Security.AccessControl;
using GitVersion.Configuration;
using GitVersion.Testing.Extensions;
using LibGit2Sharp;

namespace GitVersion.App.Tests;

[TestFixture]
[NonParallelizable]
public class ConfigurationEditTests
{
    private DirectoryInfo directory = null!;

    [SetUp]
    public void SetUp() => this.directory = Directory.CreateTempSubdirectory("gitversion-edit-");

    [TearDown]
    public void TearDown() => this.directory.Delete(true);

    [Test]
    public void GuidedPreservesExplicitDefaultsNullEmptyCollectionsAndCustomKeys()
    {
        const string original = """
            workflow: GitHubFlow/v1
            calculation:
              semantic-version-format: Loose
              next-version: '3'
              ignore:
                paths: []
              merge-message-formats:
                my.format: '^Merge'
              branches:
                main:
                  increment: Patch
                feature:
                  label: null
            output:
              branches:
                main:
                  pre-release-weight: 42
            """;
        var file = Path.Combine(this.directory.FullName, "custom.yml");
        File.WriteAllText(file, original);
        var prompts = Answers("Guided", "output.update-build-number", "false", "Continue", "Save");

        Edit(prompts, this.directory.FullName, "custom.yml").ShouldBe(0);

        var serializer = new ConfigurationSerializer();
        var expected = serializer.Deserialize<Dictionary<object, object?>>(original);
        ((Dictionary<object, object?>)expected["output"]!)["update-build-number"] = false;
        var saved = File.ReadAllText(file);
        saved.ShouldContain("next-version: '3'");
        ConfigurationSerializer.SerializeDocument(serializer.Deserialize<Dictionary<object, object?>>(saved))
            .ShouldBe(ConfigurationSerializer.SerializeDocument(expected));
    }

    [Test]
    public void BackSharesDraftAcrossModesAndRemovesOnlySelectedOverride()
    {
        var file = Path.Combine(this.directory.FullName, "GitVersion.yml");
        File.WriteAllText(file, "calculation:\n  tag-prefix: prefix\n  branches:\n    feature:\n      label: preview\n");
        var prompts = Answers("Guided", "calculation.tag-prefix", "Use inherited value", "Continue", "Back", "Back",
            "Advanced", "calculation", "branches", "Edit feature", "label", "Enter value", "new", "Back", "Back", "Back",
            "Continue", "Save");

        Edit(prompts, this.directory.FullName).ShouldBe(0);

        File.ReadAllText(file).ShouldBe("calculation:\n  branches:\n    feature:\n      label: new\n");
    }

    [TestCase("Cancel", 1)]
    [TestCase("Continue", 0)]
    public void CancelAndNoChangesPreserveOriginalBytes(string action, int code)
    {
        var file = Path.Combine(this.directory.FullName, ".GitVersion.yaml");
        File.WriteAllText(file, "# comment\r\nworkflow: GitFlow/v1\r\n", System.Text.Encoding.UTF8);
        var original = File.ReadAllBytes(file);

        Edit(Answers("Advanced", action), this.directory.FullName).ShouldBe(code);

        File.ReadAllBytes(file).ShouldBe(original);
    }

    [Test]
    public void AmbiguousDiscoveryRequiresAnExplicitFile()
    {
        this.directory.CreateSubdirectory(".git");
        var child = this.directory.CreateSubdirectory("child");
        var rootFile = Path.Combine(this.directory.FullName, "GitVersion.yml");
        var childFile = Path.Combine(child.FullName, "GitVersion.yaml");
        File.WriteAllText(rootFile, "workflow: GitFlow/v1");
        File.WriteAllText(childFile, "workflow: GitHubFlow/v1");

        Should.Throw<WarningException>(() => Edit(Answers(), child.FullName)).Message.ShouldContain("Ambiguous");
        var prompts = Answers("Guided", "output.update-build-number", "false", "Continue", "Save");
        Edit(prompts, child.FullName, "GitVersion.yaml").ShouldBe(0);
        File.ReadAllText(childFile).ShouldContain("update-build-number: false");
        File.ReadAllText(rootFile).ShouldBe("workflow: GitFlow/v1");
    }

    [Test]
    public void LinkedWorktreeChildEditsOnlyItsOwnRoot()
    {
        using var fixture = new EmptyRepositoryFixture();
        fixture.Repository.MakeATaggedCommit("1.0.0");
        var branch = fixture.Repository.CreateBranch("feature/linked");
        var worktree = new DirectoryInfo(Path.Combine(this.directory.FullName, "linked"));
        fixture.Repository.Worktrees.Add(branch.CanonicalName, "linked", worktree.FullName, false);
        var primary = Path.Combine(fixture.RepositoryPath, "GitVersion.yml");
        File.WriteAllText(primary, "workflow: GitFlow/v1");
        var linked = Path.Combine(worktree.FullName, ".GitVersion.yaml");
        File.WriteAllText(linked, "workflow: GitHubFlow/v1");
        var child = worktree.CreateSubdirectory("src/app");
        var prompts = Answers("Guided", "calculation.tag-prefix", "Enter value", "release", "Continue", "Save");

        Edit(prompts, child.FullName).ShouldBe(0);

        File.ReadAllText(primary).ShouldBe("workflow: GitFlow/v1");
        File.ReadAllText(linked).ShouldContain("tag-prefix: release");
        child.GetFiles().ShouldBeEmpty();
    }

    [Test]
    public void AtomicSaveKeepsOldReadersOnTheCompleteOriginal()
    {
        var path = Path.Combine(this.directory.FullName, "GitVersion.yml");
        var original = "workflow: GitHubFlow/v1\ncalculation:\n  label: old\n"u8.ToArray();
        File.WriteAllBytes(path, original);
        using var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        ConfigurationFileWriter.Replace(path, original, staged =>
        {
            staged.Write("workflow: "u8);
            staged.Flush();
            using var during = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var snapshot = new MemoryStream();
            during.CopyTo(snapshot);
            snapshot.ToArray().ShouldBe(original);
            staged.Write("GitFlow/v1"u8);
        });

        using var previous = new MemoryStream();
        reader.CopyTo(previous);
        previous.ToArray().ShouldBe(original);
        File.ReadAllText(path).ShouldBe("workflow: GitFlow/v1");
        this.directory.GetFiles().Length.ShouldBe(1);
    }

    [Test]
    public void FailedStagingLeavesOriginalIntactAndRemovesTemporaryFile()
    {
        var path = Path.Combine(this.directory.FullName, "GitVersion.yml");
        var original = "workflow: GitFlow/v1"u8.ToArray();
        File.WriteAllBytes(path, original);

        var error = Should.Throw<IOException>(() => ConfigurationFileWriter.Replace(path, original, staged =>
        {
            staged.Write("partial"u8);
            staged.Flush();
            throw new IOException("Simulated write failure");
        }));

        error.Message.ShouldBe("Simulated write failure");
        File.ReadAllBytes(path).ShouldBe(original);
        this.directory.GetFiles().Length.ShouldBe(1);
    }

    [Test]
    public void ReplacementWhileStagingIsNotOverwritten()
    {
        var path = Path.Combine(this.directory.FullName, "GitVersion.yml");
        var original = "workflow: GitFlow/v1"u8.ToArray();
        File.WriteAllBytes(path, original);
        var other = Path.Combine(this.directory.FullName, "external.yml");
        File.WriteAllText(other, "workflow: GitHubFlow/v1");

        Should.Throw<WarningException>(() => ConfigurationFileWriter.Replace(path, original, staged =>
        {
            staged.Write("workflow: TrunkBased/preview1"u8);
            File.Move(other, path, overwrite: true);
        })).Message.ShouldContain("changed");

        File.ReadAllText(path).ShouldBe("workflow: GitHubFlow/v1");
        this.directory.GetFiles().Length.ShouldBe(1);
    }

    [Test]
    public void WindowsSaveKeepsOwnerGroupAndProtectedAccessRules()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows file security requires Windows.");
            return;
        }

        var file = new FileInfo(Path.Combine(this.directory.FullName, "GitVersion édition.yml"));
        var original = "workflow: GitFlow/v1"u8.ToArray();
        File.WriteAllBytes(file.FullName, original);
        var security = file.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
        file.SetAccessControl(security);
        const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access;
        var expected = file.GetAccessControl().GetSecurityDescriptorSddlForm(sections);

        ConfigurationFileWriter.Replace(file.FullName, original, staged => staged.Write("workflow: GitHubFlow/v1"u8));

        File.ReadAllText(file.FullName).ShouldBe("workflow: GitHubFlow/v1");
        file.GetAccessControl().GetSecurityDescriptorSddlForm(sections).ShouldBe(expected);
    }

    [TestCase(UnixFileMode.UserRead | UnixFileMode.UserWrite)]
    [TestCase(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite)]
    public void SavesThroughSymlinkPreservingUnixPermissions(UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Unix file permissions are unavailable on Windows.");
            return;
        }

        var file = Path.Combine(this.directory.FullName, "private.yml");
        File.WriteAllText(file, "workflow: GitFlow/v1");
        File.SetUnixFileMode(file, mode);
        using var before = File.OpenHandle(file, share: FileShare.ReadWrite | FileShare.Delete);
        var owner = UnixFilePermissions.GetOwner(before);
        var link = Path.Combine(this.directory.FullName, "GitVersion.yml");
        File.CreateSymbolicLink(link, file);

        var prompts = Answers("Guided", "output.update-build-number", "false", "Continue", "Save");
        Edit(prompts, this.directory.FullName).ShouldBe(0);

        File.ResolveLinkTarget(link, true)!.FullName.ShouldBe(file);
        File.ReadAllText(file).ShouldContain("update-build-number: false");
        File.GetUnixFileMode(file).ShouldBe(mode);
        using var after = File.OpenHandle(file);
        UnixFilePermissions.GetOwner(after).ShouldBe(owner);
    }

    [Test]
    public void RetargetingSymlinkDuringPreviewDoesNotRedirectSave()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Creating symlinks requires additional permissions on Windows.");
        }

        var first = Path.Combine(this.directory.FullName, "first.yml");
        var second = Path.Combine(this.directory.FullName, "second.yml");
        const string original = "workflow: GitFlow/v1";
        File.WriteAllText(first, original);
        File.WriteAllText(second, original);
        var link = Path.Combine(this.directory.FullName, "GitVersion.yml");
        File.CreateSymbolicLink(link, first);
        var prompts = Answers("Guided", "output.update-build-number", "false", "Continue", "Save") with
        {
            Show = text =>
            {
                if (text.StartsWith("Preview", StringComparison.Ordinal))
                {
                    File.Delete(link);
                    File.CreateSymbolicLink(link, second);
                }
            }
        };

        Edit(prompts, this.directory.FullName).ShouldBe(0);

        File.ReadAllText(first).ShouldContain("update-build-number: false");
        File.ReadAllText(second).ShouldBe(original);
        File.ReadAllText(link).ShouldBe(original);
    }

    [TestCase("# external change")]
    [TestCase("workflow: GitHubFlow/v2")]
    public void RejectsExternalChangesAfterPreview(string replacement)
    {
        var file = Path.Combine(this.directory.FullName, "GitVersion.yml");
        File.WriteAllText(file, "workflow: GitHubFlow/v1");
        var prompts = Answers("Guided", "output.update-build-number", "false", "Continue", "Save") with
        {
            Show = text =>
            {
                if (text.StartsWith("Preview", StringComparison.Ordinal))
                {
                    File.WriteAllText(file, replacement);
                }
            }
        };

        Should.Throw<WarningException>(() => Edit(prompts, this.directory.FullName)).Message.ShouldContain("changed");
        File.ReadAllText(file).ShouldBe(replacement);
        this.directory.GetFiles().Length.ShouldBe(1);
    }

    [Test]
    public void RedirectedEditDoesNotWrite()
    {
        var file = Path.Combine(this.directory.FullName, "custom.yml");
        File.WriteAllText(file, "workflow: GitFlow/v1");
        var result = GitVersionHelper.ExecuteIn(this.directory.FullName, " config edit --config custom.yml", false,
            new("GITVERSION_CONFIGURATION_VERSION", "v7"), new("GITVERSION_ARGUMENT_PARSER_VERSION", "v7"));

        result.ExitCode.ShouldBe(1);
        result.StandardError!.ShouldContain("interactive terminal");
        result.StandardOutput.ShouldBeEmpty();
        File.ReadAllText(file).ShouldBe("workflow: GitFlow/v1");
    }

    [Test]
    public void RequiresExistingValidConfiguration()
    {
        var prompts = Answers();
        Should.Throw<WarningException>(() => Edit(prompts, this.directory.FullName)).Message.ShouldContain("not found");
        var file = Path.Combine(this.directory.FullName, "GitVersion.yml");
        File.WriteAllText(file, "workflow: unknown");
        Should.Throw<ConfigurationValidationException>(() => Edit(prompts, this.directory.FullName));
        File.ReadAllText(file).ShouldBe("workflow: unknown");
    }

    private static int Edit(WizardPrompts prompts, string directory, string? config = null)
    {
        using var host = CliHost.CreateCliHostBuilder(["config", "edit"]).Build();
        return host.Services.GetRequiredService<ConfigurationWizardExecutor>().RunEditor(prompts, directory, config);
    }

    private static WizardPrompts Answers(params string[] answers)
    {
        var queue = new Queue<string>(answers);
        return new WizardPrompts((_, choices) =>
        {
            var answer = queue.Dequeue();
            choices.ShouldContain(answer);
            return answer;
        }, _ => queue.Dequeue(), _ => { });
    }
}
