using System;
using GitVersion;
using GitVersion.Lib;

var version = GitVersionCalculator.Calculate(new GitVersionOptions { WorkingDirectory = args[0] });
if (version.Sha != args[1] || string.IsNullOrWhiteSpace(version.FullSemVer))
{
    throw new InvalidOperationException($"Expected a version for {args[1]}, got '{version.FullSemVer}' for '{version.Sha}'.");
}

Console.WriteLine($"{AppContext.TargetFrameworkName}: {version.FullSemVer} ({version.Sha})");
