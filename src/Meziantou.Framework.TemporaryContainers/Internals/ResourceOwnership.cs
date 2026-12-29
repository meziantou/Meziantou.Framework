using System.ComponentModel;
using System.Diagnostics;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Reads the ownership labels of a resource to tell whether the run that created it is still alive.</summary>
internal static class ResourceOwnership
{
    // Both sides of the comparison come from the operating system, but they travel through a millisecond timestamp and,
    // on some platforms, through a value the kernel only reports at second precision.
    private static readonly TimeSpan StartTimeTolerance = TimeSpan.FromSeconds(5);

    private enum OwnerStatus
    {
        /// <summary>No process with this id is running.</summary>
        Gone,

        /// <summary>A process with this id is running, and its start time is known.</summary>
        Running,

        /// <summary>A process with this id may be running, but nothing more can be said about it.</summary>
        Unknown,
    }

    /// <summary>Determines whether the resource was created by the current process, whatever session it belongs to: the watchdog of the current process and its reused containers carry no session.</summary>
    public static bool IsCreatedByCurrentProcess(IReadOnlyDictionary<string, string> labels)
    {
        var current = SessionIdentity.Current;
        return IsLabel(labels, ResourceLabels.Host, current.Host) &&
               IsLabel(labels, ResourceLabels.ProcessId, current.ProcessId) &&
               IsLabel(labels, ResourceLabels.ProcessStartTime, current.ProcessStartTime) &&
               IsSameMachine(labels, isRemoteDaemon: false);
    }

    /// <summary>Determines whether the process that created a resource is still running.</summary>
    /// <param name="labels">The labels of the resource.</param>
    /// <param name="isRemoteDaemon">Whether the daemon runs on another machine, so it can hold the resources of several machines.</param>
    /// <returns><see langword="true"/> when the owner is known to be gone; <see langword="false"/> when it is still running, or when the labels do not identify it well enough to tell.</returns>
    public static bool IsOwnerGone(IReadOnlyDictionary<string, string> labels, bool isRemoteDaemon)
    {
        // A daemon can be shared between machines, and a process id only means something on the machine that recorded
        // it. A resource created elsewhere is therefore never reported as orphaned. The host name is not enough on its
        // own: a container that runs with the network of its host has the host name of the machine and process ids of
        // its own, and so does WSL next to the Windows it runs on.
        if (!labels.TryGetValue(ResourceLabels.Host, out var host) || !string.Equals(host, SessionIdentity.Current.Host, StringComparison.Ordinal))
            return false;

        // The processes of this machine do not survive its reboot. Two machines cloned from the same image can have the
        // same identifier, so it proves nothing on a daemon that several machines use.
        if (!isRemoteDaemon && IsFromAnEarlierBoot(labels))
            return true;

        if (!IsSameMachine(labels, isRemoteDaemon))
            return false;

        if (!labels.TryGetValue(ResourceLabels.ProcessId, out var processIdText) ||
            !int.TryParse(processIdText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var processId))
        {
            return false;
        }

        // On Linux, the kernel records the start of a process in ticks since boot, a value that does not move when the
        // wall clock is adjusted, unlike the start time the other labels are derived from.
        if (labels.TryGetValue(ResourceLabels.ProcessStartTicks, out var ownerStartTicks) && ownerStartTicks.Length > 0 && SessionIdentity.Current.ProcessStartTicks.Length > 0)
        {
            if (SessionIdentity.TryReadProcessStartTicks(processId, out var startTicks))
                return !string.Equals(startTicks, ownerStartTicks, StringComparison.Ordinal);

            // The processes of the other users are hidden when /proc is mounted with hidepid, but they can still be
            // told apart from the ones that do not exist. The id may have been reused, which cannot be known here.
            return GetOwnerStatus(processId, out _) is OwnerStatus.Gone;
        }

        var status = GetOwnerStatus(processId, out var startTime);
        if (status is OwnerStatus.Gone)
            return true;

        if (status is OwnerStatus.Unknown)
            return false;

        // The process id is in use again. Whether it belongs to the owner is decided by the start time; without one in
        // the labels, the resource is left alone rather than removed from under a process that may well be the owner.
        if (!TryGetTime(labels, ResourceLabels.ProcessStartTime, out var ownerStartTime))
            return false;

        return (startTime - ownerStartTime).Duration() > StartTimeTolerance;
    }

    /// <summary>Reads a label that holds a number of milliseconds since the Unix epoch.</summary>
    /// <returns><see langword="false"/> when there is no such label, or when its value is not a time that <see cref="DateTimeOffset"/> can represent.</returns>
    public static bool TryGetTime(IReadOnlyDictionary<string, string> labels, string name, out DateTimeOffset value)
    {
        if (labels.TryGetValue(name, out var text) &&
            long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var milliseconds) &&
            milliseconds >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() &&
            milliseconds <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            value = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>A resource whose machine was not recorded is compared by host name only, which is not enough when several machines can use the daemon.</summary>
    private static bool IsSameMachine(IReadOnlyDictionary<string, string> labels, bool isRemoteDaemon)
        => labels.TryGetValue(ResourceLabels.Machine, out var machine) ? string.Equals(machine, SessionIdentity.Current.MachineId, StringComparison.Ordinal) : !isRemoteDaemon;

    private static bool IsFromAnEarlierBoot(IReadOnlyDictionary<string, string> labels)
        => IsFromAnEarlierBoot(labels, SessionIdentity.Current);

    /// <summary>Determines whether a resource was created by this machine before it was restarted: the identifier of the machine is the same, and the one that changes at each boot is not.</summary>
    internal static bool IsFromAnEarlierBoot(IReadOnlyDictionary<string, string> labels, SessionIdentity current)
        => current.StableMachineId.Length > 0 && current.MachineId.Length > 0 &&
           IsLabel(labels, ResourceLabels.StableMachine, current.StableMachineId) &&
           labels.TryGetValue(ResourceLabels.Machine, out var machine) && !string.Equals(machine, current.MachineId, StringComparison.Ordinal);

    private static bool IsLabel(IReadOnlyDictionary<string, string> labels, string name, string expected)
        => labels.TryGetValue(name, out var value) && string.Equals(value, expected, StringComparison.Ordinal);

    private static OwnerStatus GetOwnerStatus(int processId, out DateTimeOffset startTime)
    {
        startTime = default;
        try
        {
            using var process = Process.GetProcessById(processId);

            // A process that already exited can still be looked up on Unix, where it stays around as a zombie until
            // its parent reaps it.
            if (process.HasExited)
                return OwnerStatus.Gone;

            startTime = new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
            return OwnerStatus.Running;
        }
        catch (ArgumentException)
        {
            // No process with this id is running.
            return OwnerStatus.Gone;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or PlatformNotSupportedException or Win32Exception)
        {
            // The process exists but cannot be inspected, for instance because it belongs to another user. Removing
            // the resources of what may be a live run is worse than leaving them behind.
            return OwnerStatus.Unknown;
        }
    }
}
