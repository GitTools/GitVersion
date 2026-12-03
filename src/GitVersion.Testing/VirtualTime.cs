namespace GitVersion.Testing;

/// <summary>
/// VirtualTime starts at an hour before now, then each time it is called increments by a minute
/// Useful when interacting with git to make sure commits and other interactions are not at the same time
/// </summary>
public static class VirtualTime
{
    private static readonly DateTimeOffset StartTime = DateTimeOffset.Now.AddHours(-1);
    private static long _elapsedMinutes;

    /// <summary>
    /// Increments by 1 minute each time it is called
    /// </summary>
    public static DateTimeOffset Now => StartTime.AddMinutes(Interlocked.Increment(ref _elapsedMinutes));
}
