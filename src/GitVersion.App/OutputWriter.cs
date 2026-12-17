using System.Security.Cryptography;
using GitVersion.OutputVariables;

namespace GitVersion;

internal static class OutputWriter
{
    internal static void Write(IGitVersionOutputTool output, GitVersionOptions options, GitVersionVariables variables, bool updateBuildNumber)
    {
        // Both CLI paths must hold the same locks through updater disposal (including rollback).
        // Order them consistently when the JSON file is outside the update directory.
        var locks = new Stack<Mutex>();
        try
        {
            foreach (var name in Destinations(options).Select(LockName).Distinct().Order(StringComparer.Ordinal))
            {
                locks.Push(Acquire(name));
            }

            output.OutputVariables(variables, updateBuildNumber);
            output.UpdateAssemblyInfo(variables);
            output.UpdateWixVersionFile(variables);
        }
        finally
        {
            foreach (var mutex in locks)
            {
                mutex.ReleaseMutex();
                mutex.Dispose();
            }
        }
    }

    private static Mutex Acquire(string name)
    {
        var mutex = new Mutex(false, name);
        try
        {
            mutex.WaitOne();
        }
        catch (AbandonedMutexException)
        {
            // WaitOne transferred ownership when the previous writer exited.
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
        return mutex;
    }

    private static IEnumerable<string> Destinations(GitVersionOptions options)
    {
        var settings = options.AssemblySettingsInfo;
        if (settings.UpdateProjectFiles || settings.UpdateAssemblyInfo || options.WixInfo.UpdateWixVersionFile)
        {
            yield return options.WorkingDirectory;
        }
        if (options.Output.Contains(OutputType.File) && options.OutputFile is { } file)
        {
            var path = Path.GetFullPath(file);
            yield return Path.GetDirectoryName(path) ?? path;
        }
    }

    private static string LockName(string directory)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            path = path.ToUpperInvariant();
        }
        return @"Global\gitversion-output-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    }
}
