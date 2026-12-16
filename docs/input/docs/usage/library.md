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

## Local calculation

Each call reads the current HEAD, local history, tags and working tree status.
Detached HEAD follows the local CLI's branch inference. CI branch hints do not
override HEAD. Configuration formats can still read environment variables.

Use a working tree with full history and the tags you need. Bare and shallow
repositories are unsupported. The library does not launch Git or GitVersion,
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
