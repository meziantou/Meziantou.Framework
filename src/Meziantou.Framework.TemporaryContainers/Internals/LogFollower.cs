using System.Diagnostics;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Tells when a command that follows the logs of a container, and does not end with the container, has printed the last entries.</summary>
internal sealed class LogFollower
{
    /// <summary>The time between two inspections of a container whose logs are followed.</summary>
    public static readonly TimeSpan InspectInterval = TimeSpan.FromMilliseconds(500);

    // The time without an entry, once the container exited, after which the command has nothing left to print
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(500);

    private long _lastActivity;
    private volatile bool _hasEntries;

    /// <summary>Whether the command printed at least one entry.</summary>
    public bool HasEntries => _hasEntries;

    /// <summary>Records an entry. Called by the threads that read the output of the command.</summary>
    public void OnEntry()
    {
        _hasEntries = true;
        Volatile.Write(ref _lastActivity, Stopwatch.GetTimestamp());
    }

    /// <summary>Starts the quiet period, unless an entry starts it again later.</summary>
    public void OnContainerExited() => Volatile.Write(ref _lastActivity, Stopwatch.GetTimestamp());

    /// <summary>Gets the time left before the command is considered done, which is not positive once it is.</summary>
    public TimeSpan GetRemainingQuietPeriod() => QuietPeriod - Stopwatch.GetElapsedTime(Volatile.Read(ref _lastActivity));
}
