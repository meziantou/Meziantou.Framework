using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Identifies the run that created a resource: the process, on the machine it ran on.</summary>
/// <param name="SessionId">An identifier of the run, regenerated every time the library is loaded.</param>
/// <param name="Host">The machine the run happened on.</param>
/// <param name="ProcessId">The id of the process.</param>
/// <param name="ProcessStartTime">The start time of the process, in milliseconds since the Unix epoch, or an empty string when it could not be read. Process ids are reused, so the start time is what tells the owner apart from an unrelated process that inherited its id.</param>
internal sealed partial record SessionIdentity(string SessionId, string Host, string ProcessId, string ProcessStartTime)
{
    // The kernel gives this number to the process id namespace it creates at boot. The other namespaces are the ones of containers.
    private const string InitialProcessIdNamespace = "pid:[4026531836]";

    /// <summary>The identity of the current run.</summary>
    public static SessionIdentity Current { get; } = new(
        Guid.NewGuid().ToString("N"),
        Environment.MachineName,
        Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
        GetCurrentProcessStartTime())
    {
        MachineId = GetMachineId(),
        StableMachineId = GetStableMachineId(),
        ProcessStartTicks = GetProcessStartTicks(Environment.ProcessId) ?? "",
    };

    /// <summary>What tells two machines, or two process id spaces of one machine, apart when they share a host name: a process in a container that runs with the network of its host, WSL and the Windows it runs on. An empty string when nothing better than the host name is known.</summary>
    public string MachineId { get; init; } = "";

    /// <summary>What identifies a Linux machine across its reboots, unlike <see cref="MachineId"/>. An empty string on the other platforms, whose <see cref="MachineId"/> does not change, and in a container: another container of the machine can be running with the processes of another namespace.</summary>
    public string StableMachineId { get; init; } = "";

    /// <summary>The start time of the process as the Linux kernel records it: clock ticks since boot, which, unlike a wall-clock time, does not move when the clock of the machine is adjusted. An empty string on the other platforms.</summary>
    public string ProcessStartTicks { get; init; } = "";

    private static string GetCurrentProcessStartTime()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or NotSupportedException)
        {
            // Without a start time the owner can still be identified by its process id, only less reliably.
            return "";
        }
    }

    private static string GetMachineId()
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // The boot id tells machines apart; the process id namespace tells apart the containers of one machine,
                // whose processes all look like processes of the machine to each other otherwise.
                var bootId = File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim();
                var pidNamespace = new FileInfo("/proc/self/ns/pid").LinkTarget ?? "";
                return "linux:" + bootId + ":" + pidNamespace;
            }

            if (OperatingSystem.IsWindows())
            {
                var machineGuid = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", defaultValue: null) as string;
                return string.IsNullOrEmpty(machineGuid) ? "" : "windows:" + machineGuid;
            }

            if (OperatingSystem.IsMacOS())
                return GetMacOSHostId() is { } hostId ? "macos:" + hostId.ToString("D") : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or DllNotFoundException or EntryPointNotFoundException)
        {
        }

        return "";
    }

    private static string GetStableMachineId()
    {
        if (!OperatingSystem.IsLinux())
            return "";

        try
        {
            return GetStableMachineId(new FileInfo("/proc/self/ns/pid").LinkTarget, File.ReadAllText("/etc/machine-id"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>Computes the identifier of a Linux machine. The content of <c>/etc/machine-id</c> is confidential, so it is hashed before it is written in a label.</summary>
    internal static string GetStableMachineId(string? processIdNamespace, string machineId)
    {
        machineId = machineId.Trim();

        // The file holds "uninitialized" during the first boot of an image
        if (processIdNamespace is not InitialProcessIdNamespace || machineId.Length is not 32)
            return "";

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("Meziantou.Framework.TemporaryContainers:" + machineId)));
    }

    private static Guid? GetMacOSHostId()
    {
        var id = new byte[16];
        var timeout = new TimeSpec { Seconds = 5 };
        return GetHostUuid(id, in timeout) is 0 ? new Guid(id, bigEndian: true) : null;
    }

#if NET11_0_OR_GREATER
    [LibraryImport("libc", EntryPoint = "gethostuuid")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static safe partial int GetHostUuid([Out] byte[] id, in TimeSpec timeout);
#else
    [DllImport("libc", EntryPoint = "gethostuuid", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
    private static safe extern int GetHostUuid([Out] byte[] id, in TimeSpec timeout);
#endif

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec
    {
        public nint Seconds;
        public nint Nanoseconds;
    }

    /// <summary>Reads the start time of a process, in clock ticks since boot, from <c>/proc/&lt;pid&gt;/stat</c>. Returns <see langword="null"/> when the process does not exist or the platform is not Linux.</summary>
    internal static string? GetProcessStartTicks(int processId)
    {
        if (!OperatingSystem.IsLinux())
            return null;

        return TryReadProcessStartTicks(processId, out var startTicks) ? startTicks : null;
    }

    /// <summary>Reads the start time of a process on Linux.</summary>
    /// <param name="processId">The id of the process.</param>
    /// <param name="startTicks">The start time, or <see langword="null"/> when the process already exited.</param>
    /// <returns><see langword="false"/> when the file cannot be read: the process does not exist, or it belongs to another user and <c>/proc</c> is mounted with <c>hidepid</c>.</returns>
    internal static bool TryReadProcessStartTicks(int processId, out string? startTicks)
    {
        try
        {
            startTicks = ParseStartTicks(File.ReadAllText(string.Create(CultureInfo.InvariantCulture, $"/proc/{processId}/stat")));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            startTicks = null;
            return false;
        }
    }

    /// <summary>Reads the start time out of the content of <c>/proc/&lt;pid&gt;/stat</c>. The name of the process comes second, between parentheses, and can itself contain spaces and parentheses, so the fields are counted from the last closing one: the state is field 3 and the start time field 22.</summary>
    internal static string? ParseStartTicks(string stat)
    {
        var nameEnd = stat.LastIndexOf(')', StringComparison.Ordinal);
        if (nameEnd < 0)
            return null;

        var fields = stat[(nameEnd + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        const int StartTimeIndex = 22 - 3;
        if (fields.Length <= StartTimeIndex)
            return null;

        // A zombie is a process that already exited and waits for its parent to collect its exit code.
        if (fields[0] is "Z" or "X")
            return null;

        return fields[StartTimeIndex];
    }
}
