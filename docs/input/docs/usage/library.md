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

The same call works in a compatible Cake host with the package referenced.
It returns a `GitVersion.OutputVariables.GitVersionVariables` record from
`GitVersion.Core`. Version components such as `Major` are strings.
Calculation errors reach the caller as exceptions.

Pass the working tree root or a directory inside it. GitVersion discovers
configuration at the root. To select a file, pass an absolute path or a path
relative to that root, even when calling from a subdirectory.

```csharp
var version = GitVersionCalculator.Calculate(repositoryPath, "config/version.yml");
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

Omit `ConfigurationFile` to discover the file at the repository root.
`OnlyTrackedBranches` controls branch inference for detached HEAD. The
calculator leaves your options unchanged. It rejects repository URLs, clone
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

<a href="/api" class="btn btn-primary">Explore the GitVersion.Core library API</a>
