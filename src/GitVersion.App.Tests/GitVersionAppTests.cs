using System.Diagnostics.CodeAnalysis;
using GitVersion.Telemetry;
using Microsoft.Extensions.Hosting;

namespace GitVersion.App.Tests;

/// <summary>Verifies CLI error reporting and host shutdown when execution fails.</summary>
[NonParallelizable]
public class GitVersionAppTests
{
    /// <summary>Keeps the original error and failure exit code after the caller has cancelled.</summary>
    [Test]
    public async Task CancelledInvocationStillReportsExecutorErrorAndStopsHost()
    {
        const string message = "Executor failed after cancellation.";
        var executor = new ThrowingExecutor(message);
        var builder = CliHost.CreateCliHostBuilder(["--telemetry-opt-out"]);
        builder.Services.AddSingleton<IGitVersionExecutor>(executor);
        builder.Services.AddSingleton<ITelemetryReporter>(new DisabledTelemetryReporter());
        using var host = builder.Build();
        var app = host.Services.GetRequiredService<GitVersionApp>();
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var originalError = Console.Error;
        var originalExitCode = SysEnv.ExitCode;
        using var error = new StringWriter();
        try
        {
            Console.SetError(error);
            SysEnv.ExitCode = 0;

            await app.RunAsync(cancellation.Token);

            error.ToString().ShouldBe(message + SysEnv.NewLine);
            SysEnv.ExitCode.ShouldBe(1);
            lifetime.ApplicationStopping.IsCancellationRequested.ShouldBeTrue();
            executor.Calls.ShouldBe(1);
        }
        finally
        {
            Console.SetError(originalError);
            SysEnv.ExitCode = originalExitCode;
        }
    }

    /// <summary>Fails version execution without depending on repository state.</summary>
    private sealed class ThrowingExecutor(string message) : IGitVersionExecutor
    {
        internal int Calls { get; private set; }

        /// <summary>Records execution and throws the failure used by the regression.</summary>
        [SuppressMessage("Major Code Smell", "S1172:Unused method parameters should be removed",
            Justification = "IGitVersionExecutor requires options; this test double always fails.")]
        public int Execute(GitVersionOptions gitVersionOptions)
        {
            Calls++;
            throw new InvalidOperationException(message);
        }
    }
}
