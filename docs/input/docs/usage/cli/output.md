---
Order: 30
Title: Use version output
Description: Read version variables in scripts and pass them to builds.
---
By default GitVersion writes a JSON object containing its [version variables][version-variables].

## Calculate once and reuse the result

```shell
gitversion calculate --config GitVersion.yml > version.json
gitversion output --input version.json --show-variable FullSemVer
gitversion output --input version.json --output buildserver
gitversion calculate | gitversion output --update-project-files 'src/**/*.csproj'
gitversion calculate | gitversion output --output dotenv
```

`calculate` uses normal repository preparation and caching. It writes one complete
variables object and a newline. It skips build-agent output, build-number changes
and AssemblyInfo, project and WiX updates.
`output` works outside Git. Supply the complete JSON from this CLI via redirected
stdin or `--input -`. An explicit filename takes precedence over stdin.
Use trusted snapshots for build commands and file updates. Dotenv writes text
with the `GitVersion_` prefix and leaves the parent shell unchanged.
For build-server and dotenv output, each snapshot value must fit on one line.
Use JSON to preserve multiline values.

For `output`, relative input, configuration and output filenames use the invocation
directory. Update discovery and quoted globs use the target directory. JSON is the
default output. With `--output file`, the default filename is `GitVersion.json`.

Build-server output resolves `update-build-number` from the preset, then the
configuration file, then `--override-config output.update-build-number=false`
(or `true`). Use `--config` to select an existing file explicitly. Otherwise,
only the target directory is checked for `GitVersion.yml`, `GitVersion.yaml`,
`.GitVersion.yml` or `.GitVersion.yaml`. Multiple matches are an error.
Other outputs skip configuration unless requested. Configuration cannot change
assembly, informational or custom version values already in the snapshot.
Run `calculate` again to change them. Invalid input or configuration stops output
before writes. Combined and snapshot commands serialize updates to the same target
directory on the same machine. A later write failure can leave earlier writes in place.

## JSON and a single variable

```shell
dotnet-gitversion
dotnet-gitversion --show-variable SemVer
```

Use `SemVer` when you need the semantic version, or select another variable for the target consuming it. See [formatting syntax][formatting-syntax] for custom formats.

## Write a JSON file

```shell
dotnet-gitversion --output file --output-file gitversion.json
```

Pass this file to later steps or jobs using your CI provider's artifact mechanism.

## Build-server output

```shell
dotnet-gitversion --output buildserver
```

On a supported build server, this uses the provider's variable and build-number mechanisms. Follow the [CI integration guide][ci-integration-guide] for exact names and job/step scope.

## Dotenv output

```shell
dotnet-gitversion --output dotenv > gitversion.env
```

Load the file using your runner's or application's dotenv support. Writing a file does not automatically export variables into the invoking shell or later jobs.

## .NET assemblies

Use the [MSBuild task][msbuild-task] or [assembly patching][assembly-patching] to put version values into build artifacts. Select the assembly variables or formatting rules appropriate for those artifacts.

[version-variables]: /docs/reference/variables

[formatting-syntax]: /docs/reference/custom-formatting

[ci-integration-guide]: /docs/reference/build-servers

[msbuild-task]: /docs/usage/msbuild

[assembly-patching]: /docs/usage/cli/assembly-patch
