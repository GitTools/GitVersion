---
Order: 40
Title: Library
Description: |
    Calculate version variables directly from a local Git working tree in C#.
CardIcon: library.svg
RedirectFrom: docs/usage/nuget-library
---

## Calculate a version in C#

Install `GitVersion.Lib` in a .NET 10 or .NET 11 project.

```shell
dotnet add package GitVersion.Lib
```

```csharp
using GitVersion.Lib;

var version = GitVersionCalculator.Calculate(Directory.GetCurrentDirectory());
Console.WriteLine($"{version.FullSemVer} ({version.Sha})");
```

The call returns a `GitVersion.OutputVariables.GitVersionVariables` record from
`GitVersion.Core`. Version components such as `Major` are strings.
Calculation errors reach the caller as exceptions.

Pass the working tree root or a directory inside it. GitVersion discovers
configuration at the root. To select a file, pass an absolute path or a path
relative to that root, even when calling from a subdirectory.

```csharp
using GitVersion.Lib;

var version = GitVersionCalculator.Calculate(Directory.GetCurrentDirectory(), "config/version.yml");
Console.WriteLine(version.FullSemVer);
```

## Pass calculation options

Use the existing `GitVersionOptions` type from `GitVersion.Core` to apply
overrides to one calculation. Use nested dictionaries matching the v7
configuration sections.

```csharp
using GitVersion;
using GitVersion.Lib;

var options = new GitVersionOptions
{
    WorkingDirectory = Directory.GetCurrentDirectory(),
    ConfigurationInfo =
    {
        ConfigurationFile = "config/version.yml",
        OverrideConfiguration = new Dictionary<object, object?>
        {
            ["output"] = new Dictionary<object, object?>
            {
                ["custom-version-format"] = "build-{Major}.{Minor}.{Patch}"
            }
        }
    },
    Settings = { OnlyTrackedBranches = true }
};

var version = GitVersionCalculator.Calculate(options);
Console.WriteLine(version.CustomVersion);
```

The calculator reads these members of `GitVersionOptions`.

| Member | Effect |
| --- | --- |
| `WorkingDirectory` | Starts repository discovery in this directory. |
| `ConfigurationInfo.ConfigurationFile` | Requires the specified file. Omit it for discovery at the repository root. |
| `ConfigurationInfo.OverrideConfiguration` | Applies configuration values for this call only. |
| `Settings.OnlyTrackedBranches` | Excludes untracked local branches when inferring a branch for detached HEAD. |
| `Settings.AllowShallow` | Permits incomplete history, which can change the calculated version. |

The calculator leaves your options unchanged. It rejects repository URLs, clone
paths, branch names and commit selectors. CLI output and file-update options
have no effect.

## Local calculation

Calculation starts from local HEAD. `Sha` identifies the commit GitVersion
selects after applying the configuration’s ignore rules. If the tip is ignored,
`Sha` can identify an ancestor. `UncommittedChanges` still describes the current
working tree relative to the checked-out tip. Read HEAD directly if you need
the exact commit being built.

Detached HEAD follows the local CLI's branch inference. CI branch hints do not
override HEAD. Configuration formats can still read environment variables.

Use a working tree with full history and the tags you need. Bare repositories
are unsupported. Shallow repositories are rejected by default. You can set
`Settings.AllowShallow = true` to use only the available history, which may
produce a different version. The library does not launch Git or GitVersion,
clone, fetch, update refs, write a cache, change build numbers or edit files.
Prepare the checkout before calling it. Missing history can affect the version
or cause calculation to fail.

To compare the explicit configuration example with the CLI, run this command
from the repository root without CI branch overrides.

```shell
gitversion --config config/version.yml --no-normalize --no-fetch --no-cache
```

If you omitted `configPath` in C#, omit `--config config/version.yml` too.
Run from the root so the CLI discovers the same configuration file.

## Handle calculation errors

If you specify a configuration file, GitVersion requires it to exist.
A missing file raises `FileNotFoundException` and a missing parent directory
raises `DirectoryNotFoundException`. Both derive from `IOException`. This console
example reports the error and returns a nonzero exit code in either case.

```csharp
using GitVersion;
using GitVersion.Lib;

try
{
    var version = GitVersionCalculator.Calculate(Directory.GetCurrentDirectory(), "config/version.yml");
    Console.WriteLine(version.FullSemVer);
    return 0;
}
catch (IOException error)
{
    Console.Error.WriteLine(error.Message);
}
catch (SharpYaml.YamlException error)
{
    Console.Error.WriteLine($"Invalid YAML: {error.Message}");
}
catch (GitVersionException error)
{
    Console.Error.WriteLine(error.Message);
}

return 1;
```

Malformed YAML can raise `SharpYaml.YamlException` before GitVersion validates
the configuration. Valid YAML with unsupported settings can raise
`GitVersionException`, as can unreadable Git objects.

A missing working directory raises `DirectoryNotFoundException`.
A directory outside a working tree or an unsupported repository selector raises
`ArgumentException`. A shallow checkout raises `InvalidOperationException` by
default. Fetch the full history before retrying if you need an accurate version.

## Use Cake Frosting

In a .NET 10 console project inside the repository, install both packages.

```shell
dotnet add package Cake.Frosting --version 7.1.0
dotnet add package GitVersion.Lib
```

Replace `Program.cs` with this default task. It uses Cake's working directory
so the same task works from the repository root or a subdirectory.

```csharp
using Cake.Core;
using Cake.Frosting;
using GitVersion.Lib;

return new CakeHost().UseContext<BuildContext>().Run(args);

public sealed class BuildContext(ICakeContext context) : FrostingContext(context) { }

[TaskName("Default")]
public sealed class VersionTask : FrostingTask<BuildContext>
{
    public override void Run(BuildContext context)
    {
        var version = GitVersionCalculator.Calculate(context.Environment.WorkingDirectory.FullPath);
        Console.WriteLine(version.FullSemVer);
    }
}
```

Run `dotnet run` from the project directory. The task prints the full semantic
version, including build metadata when present.

See the [GitVersionCalculator API reference][calculator] for all overloads.

[calculator]: /api/GitVersion.Lib/GitVersionCalculator
