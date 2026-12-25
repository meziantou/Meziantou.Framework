using System.Diagnostics;
using System.Runtime.Versioning;

namespace Meziantou.Framework.Unix.ControlGroups;

/// <summary>Represents a cgroup v2 control group for managing and limiting resource usage of processes.</summary>
/// <remarks>
/// Getters that read a single interface file return <see cref="CGroupValue{T}"/>, which distinguishes a value from
/// the three ways a value can be absent: the file does not exist (the controller is not enabled on the parent cgroup,
/// or the kernel does not support the feature), the file holds no limit (<c>max</c>), or the file holds content this
/// library does not understand. Reading a cgroup that no longer exists throws <see cref="DirectoryNotFoundException"/>,
/// so a stale instance does not look like a cgroup without controllers.
/// <para>
/// The methods that write an interface file never create it: they throw <see cref="FileNotFoundException"/> when it does
/// not exist (the controller is not enabled on the parent cgroup, the kernel does not support the feature, or cgroups v2
/// is not mounted at <c>/sys/fs/cgroup</c>), and <see cref="DirectoryNotFoundException"/> when the cgroup does not exist.
/// </para>
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed partial class CGroup2
{
    private const string CGroupV2MountPoint = "/sys/fs/cgroup";

    // Every cgroup of a cgroups v2 hierarchy has this file, the root included, and no cgroup of cgroups v1 has it
    private const string ControllersFileName = "cgroup.controllers";

    private readonly string _path;

    /// <summary>Gets the name of the cgroup.</summary>
    public string Name { get; }

    /// <summary>Gets the full path to the cgroup directory.</summary>
    internal string Path => _path;

    /// <summary>Gets the parent cgroup, or null if this is the root cgroup.</summary>
    public CGroup2? Parent { get; }

    /// <summary>Creates a new cgroup instance at the specified path.</summary>
    /// <param name="name">The name of the cgroup (relative to parent, or absolute path from /sys/fs/cgroup).</param>
    /// <param name="parent">The parent cgroup, or null for root-level cgroups.</param>
    internal CGroup2(string name, CGroup2? parent)
    {
        Name = name;
        Parent = parent;

        if (parent is null)
        {
            // Root level cgroup or absolute path
            _path = name.StartsWith('/', StringComparison.Ordinal) ? name : System.IO.Path.Combine(CGroupV2MountPoint, name);
        }
        else
        {
            _path = System.IO.Path.Combine(parent._path, name);
        }
    }

    /// <summary>Gets the root cgroup.</summary>
    public static CGroup2 Root => new(CGroupV2MountPoint, parent: null);

    /// <summary>Gets an existing child cgroup without creating it.</summary>
    /// <param name="name">The name of the child cgroup.</param>
    /// <returns>The child cgroup.</returns>
    public CGroup2? GetChild(string name)
    {
        ValidateSegment(name, nameof(name));

        if (!Directory.Exists(System.IO.Path.Combine(_path, name)))
            return null;

        return new CGroup2(name, this);
    }

    /// <summary>Creates or gets a child cgroup.</summary>
    /// <param name="name">The name of the child cgroup.</param>
    /// <returns>The child cgroup.</returns>
    /// <exception cref="DirectoryNotFoundException">This cgroup does not exist. It is not created again, because it would not have its limits.</exception>
    /// <exception cref="PlatformNotSupportedException">This cgroup is not part of a cgroups v2 file system, for instance because the machine uses cgroups v1.</exception>
    /// <exception cref="UnauthorizedAccessException">The process is not allowed to create a child of this cgroup.</exception>
    /// <exception cref="IOException">The kernel refuses to create the child cgroup.</exception>
    public CGroup2 CreateOrGetChild(string name)
    {
        ValidateSegment(name, nameof(name));
        EnsureIsCGroupV2();

        var child = new CGroup2(name, this);
        CreateDirectory(child._path);
        return child;
    }

    /// <summary>Deletes this cgroup. The cgroup must be empty (no processes and no child cgroups).</summary>
    /// <exception cref="IOException">If the cgroup cannot be deleted.</exception>
    public void Delete()
    {
        Directory.Delete(_path);
    }

    /// <summary>Checks if this cgroup exists.</summary>
    public bool Exists() => Directory.Exists(_path);

    #region Process Management

    /// <summary>Adds a process to this cgroup.</summary>
    /// <param name="process">The process to add.</param>
    public void AssociateProcess(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        AssociateProcess(process.Id);
    }

    /// <summary>Adds a process to this cgroup by its PID.</summary>
    /// <param name="pid">The process ID.</param>
    public void AssociateProcess(int pid)
    {
        WriteFile("cgroup.procs", pid.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Adds a thread to this cgroup by its TID.</summary>
    /// <param name="tid">The thread ID.</param>
    public void AssociateThread(int tid)
    {
        WriteFile("cgroup.threads", tid.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Gets all process IDs in this cgroup.</summary>
    /// <exception cref="DirectoryNotFoundException">The cgroup does not exist.</exception>
    public IEnumerable<int> GetProcesses() => ParseIds(ReadFile("cgroup.procs"));

    /// <summary>Gets all thread IDs in this cgroup.</summary>
    /// <exception cref="FileNotFoundException">The running kernel does not support thread mode (Linux 4.14+).</exception>
    /// <exception cref="DirectoryNotFoundException">The cgroup does not exist.</exception>
    public IEnumerable<int> GetThreads() => ParseIds(ReadFile("cgroup.threads"));

    #endregion

    #region Controllers

    /// <summary>Gets the list of available controllers.</summary>
    /// <exception cref="DirectoryNotFoundException">The cgroup does not exist.</exception>
    public IEnumerable<string> GetAvailableControllers()
    {
        return ReadFile("cgroup.controllers").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Gets the list of enabled controllers in the subtree.</summary>
    /// <returns>The enabled controllers, or an empty sequence when the subtree enables none.</returns>
    /// <exception cref="DirectoryNotFoundException">The cgroup does not exist.</exception>
    public IEnumerable<string> GetEnabledControllers()
    {
        return ReadFile("cgroup.subtree_control").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Set multiple controllers in the subtree.</summary>
    /// <param name="controllers">The controller names.</param>
    public void SetControllers(params ReadOnlySpan<string> controllers)
    {
        var sb = new StringBuilder();
        foreach (var controller in controllers)
        {
            if (sb.Length > 0)
                sb.Append(' ');

            if (!controller.StartsWith('+', StringComparison.Ordinal) && !controller.StartsWith('-', StringComparison.Ordinal))
            {
                sb.Append('+');
            }

            sb.Append(controller);
        }

        WriteFile("cgroup.subtree_control", sb.ToString());
    }

    #endregion

    #region CPU Controller

    /// <summary>Sets the CPU weight (relative share of CPU time).</summary>
    /// <param name="weight">Weight value between 1 and 10000 (default is 100).</param>
    public void SetCpuWeight(int weight)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(weight, 1, nameof(weight));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(weight, 10000, nameof(weight));
        WriteFile("cpu.weight", weight.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Gets the CPU weight.</summary>
    /// <returns>The weight. The value is never <see cref="CGroupValueState.NotConfigured"/>: a cgroup with the CPU controller enabled always has a weight.</returns>
    public CGroupValue<int> GetCpuWeight() => ParseInt32(ReadFileOrNull("cpu.weight"));

    /// <summary>Sets the CPU maximum bandwidth limit.</summary>
    /// <param name="maxMicroseconds">Maximum time in microseconds that the cgroup can run during one period.</param>
    /// <param name="periodMicroseconds">Period in microseconds (default is 100000 = 100ms).</param>
    public void SetCpuMax(long? maxMicroseconds, long periodMicroseconds = 100000)
    {
        if (maxMicroseconds.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maxMicroseconds.Value, nameof(maxMicroseconds));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(periodMicroseconds, nameof(periodMicroseconds));

        var maxStr = maxMicroseconds.HasValue ? maxMicroseconds.Value.ToString(CultureInfo.InvariantCulture) : "max";
        WriteFile("cpu.max", $"{maxStr} {periodMicroseconds.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>Removes the CPU maximum bandwidth limit. The period is left unchanged.</summary>
    public void RemoveCpuMax()
    {
        // cpu.max accepts "max" on its own, which clears the quota and keeps the configured period.
        WriteFile("cpu.max", "max");
    }

    /// <summary>Gets the CPU maximum bandwidth limit.</summary>
    /// <returns>
    /// The quota and period. The value is never <see cref="CGroupValueState.NotConfigured"/>: the period is meaningful
    /// even when the quota is unlimited, so an unlimited quota is reported as <see cref="CpuMax.MaxMicroseconds"/>
    /// being <see langword="null"/> rather than by the state.
    /// </returns>
    public CGroupValue<CpuMax> GetCpuMax() => ParseCpuMax(ReadFileOrNull("cpu.max"));

    #endregion

    #region Memory Controller

    /// <summary>Sets the memory maximum limit in bytes.</summary>
    /// <param name="bytes">Maximum memory in bytes, or null for no limit.</param>
    public void SetMemoryMax(long? bytes)
    {
        if (bytes.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes.Value, nameof(bytes));
        }

        var value = bytes.HasValue ? bytes.Value.ToString(CultureInfo.InvariantCulture) : "max";
        WriteFile("memory.max", value);
    }

    /// <summary>Gets the memory maximum limit in bytes.</summary>
    /// <returns>The limit, or <see cref="CGroupValueState.NotConfigured"/> when memory is unlimited.</returns>
    public CGroupValue<long> GetMemoryMax() => ReadLimit("memory.max");

    /// <summary>Sets the memory high limit (soft limit with throttling).</summary>
    /// <param name="bytes">High memory limit in bytes, or null for no limit.</param>
    public void SetMemoryHigh(long? bytes)
    {
        if (bytes.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes.Value, nameof(bytes));
        }

        var value = bytes.HasValue ? bytes.Value.ToString(CultureInfo.InvariantCulture) : "max";
        WriteFile("memory.high", value);
    }

    /// <summary>Gets the memory high limit in bytes.</summary>
    /// <returns>The limit, or <see cref="CGroupValueState.NotConfigured"/> when there is no limit.</returns>
    public CGroupValue<long> GetMemoryHigh() => ReadLimit("memory.high");

    /// <summary>Sets the memory low limit (best-effort protection).</summary>
    /// <param name="bytes">Low memory limit in bytes, or null for no protection.</param>
    public void SetMemoryLow(long? bytes)
    {
        if (bytes.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes.Value, nameof(bytes));
        }

        var value = bytes.HasValue ? bytes.Value.ToString(CultureInfo.InvariantCulture) : "0";
        WriteFile("memory.low", value);
    }

    /// <summary>Gets the memory low limit in bytes.</summary>
    /// <returns>
    /// The protection level: <c>0</c> when there is no protection, and <see cref="long.MaxValue"/> when all the memory is
    /// protected (<c>max</c>). The value is never <see cref="CGroupValueState.NotConfigured"/>.
    /// </returns>
    public CGroupValue<long> GetMemoryLow() => ParseMemoryProtection(ReadFileOrNull("memory.low"));

    /// <summary>Sets the memory min limit (hard protection).</summary>
    /// <param name="bytes">Min memory limit in bytes, or null for no protection.</param>
    public void SetMemoryMin(long? bytes)
    {
        if (bytes.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes.Value, nameof(bytes));
        }

        var value = bytes.HasValue ? bytes.Value.ToString(CultureInfo.InvariantCulture) : "0";
        WriteFile("memory.min", value);
    }

    /// <summary>Gets the memory min limit in bytes.</summary>
    /// <returns>
    /// The protection level: <c>0</c> when there is no protection, and <see cref="long.MaxValue"/> when all the memory is
    /// protected (<c>max</c>). The value is never <see cref="CGroupValueState.NotConfigured"/>.
    /// </returns>
    public CGroupValue<long> GetMemoryMin() => ParseMemoryProtection(ReadFileOrNull("memory.min"));

    /// <summary>Gets the current memory usage in bytes.</summary>
    /// <returns>The usage. The value is never <see cref="CGroupValueState.NotConfigured"/>: a cgroup with the memory controller enabled always reports a usage.</returns>
    public CGroupValue<long> GetMemoryCurrent() => ReadCount("memory.current");

    /// <summary>Sets the swap maximum limit in bytes.</summary>
    /// <param name="bytes">Maximum swap in bytes, or null for no limit.</param>
    public void SetSwapMax(long? bytes)
    {
        if (bytes.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes.Value, nameof(bytes));
        }

        var value = bytes.HasValue ? bytes.Value.ToString(CultureInfo.InvariantCulture) : "max";
        WriteFile("memory.swap.max", value);
    }

    /// <summary>Gets the swap maximum limit in bytes.</summary>
    /// <returns>The limit, or <see cref="CGroupValueState.NotConfigured"/> when there is no limit.</returns>
    public CGroupValue<long> GetSwapMax() => ReadLimit("memory.swap.max");

    #endregion

    #region IO Controller

    /// <summary>Sets the IO weight for a device.</summary>
    /// <param name="major">Device major number.</param>
    /// <param name="minor">Device minor number.</param>
    /// <param name="weight">Weight value between 1 and 10000 (default is 100).</param>
    public void SetIoWeight(int major, int minor, int weight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(weight);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(weight, 10000);
        WriteFile("io.weight", $"{major.ToString(CultureInfo.InvariantCulture)}:{minor.ToString(CultureInfo.InvariantCulture)} {weight.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>Sets the default IO weight.</summary>
    /// <param name="weight">Weight value between 1 and 10000 (default is 100).</param>
    public void SetDefaultIoWeight(int weight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(weight);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(weight, 10000);
        WriteFile("io.weight", $"default {weight.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>Sets IO bandwidth limits for a device. When every limit is null, the limits of the device are removed.</summary>
    /// <param name="major">Device major number.</param>
    /// <param name="minor">Device minor number.</param>
    /// <param name="readBytesPerSecond">Read bandwidth limit in bytes per second, or null for no limit.</param>
    /// <param name="writeBytesPerSecond">Write bandwidth limit in bytes per second, or null for no limit.</param>
    /// <param name="readIopsPerSecond">Read IOPS limit, or null for no limit.</param>
    /// <param name="writeIopsPerSecond">Write IOPS limit, or null for no limit.</param>
    public void SetIoMax(int major, int minor, long? readBytesPerSecond = null, long? writeBytesPerSecond = null, long? readIopsPerSecond = null, long? writeIopsPerSecond = null)
    {
        if (readBytesPerSecond is null && writeBytesPerSecond is null && readIopsPerSecond is null && writeIopsPerSecond is null)
        {
            RemoveIoMax(major, minor);
            return;
        }

        var sb = new StringBuilder();
        sb.Append($"{major.ToString(CultureInfo.InvariantCulture)}:{minor.ToString(CultureInfo.InvariantCulture)}");

        if (readBytesPerSecond.HasValue)
        {
            sb.Append($" rbps={readBytesPerSecond.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (writeBytesPerSecond.HasValue)
        {
            sb.Append($" wbps={writeBytesPerSecond.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (readIopsPerSecond.HasValue)
        {
            sb.Append($" riops={readIopsPerSecond.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (writeIopsPerSecond.HasValue)
        {
            sb.Append($" wiops={writeIopsPerSecond.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        WriteFile("io.max", sb.ToString());
    }

    /// <summary>Removes IO limits for a device.</summary>
    /// <param name="major">Device major number.</param>
    /// <param name="minor">Device minor number.</param>
    public void RemoveIoMax(int major, int minor)
    {
        WriteFile("io.max", $"{major.ToString(CultureInfo.InvariantCulture)}:{minor.ToString(CultureInfo.InvariantCulture)} rbps=max wbps=max riops=max wiops=max");
    }

    #endregion

    #region PID Controller

    /// <summary>Sets the maximum number of processes (PIDs) allowed.</summary>
    /// <param name="max">Maximum number of processes, or null for no limit.</param>
    public void SetPidsMax(long? max)
    {
        if (max.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(max.Value, nameof(max));
        }

        var value = max.HasValue ? max.Value.ToString(CultureInfo.InvariantCulture) : "max";
        WriteFile("pids.max", value);
    }

    /// <summary>Gets the maximum number of processes allowed.</summary>
    /// <returns>The limit, or <see cref="CGroupValueState.NotConfigured"/> when there is no limit.</returns>
    public CGroupValue<long> GetPidsMax() => ReadLimit("pids.max");

    /// <summary>Gets the current number of processes.</summary>
    /// <returns>The number of processes. The value is never <see cref="CGroupValueState.NotConfigured"/>: a cgroup with the PID controller enabled always reports a count.</returns>
    public CGroupValue<long> GetPidsCurrent() => ReadCount("pids.current");

    #endregion

    #region Freezer

    /// <summary>Freezes all processes in this cgroup.</summary>
    public void Freeze()
    {
        WriteFile("cgroup.freeze", "1");
    }

    /// <summary>Unfreezes all processes in this cgroup.</summary>
    public void Unfreeze()
    {
        WriteFile("cgroup.freeze", "0");
    }

    /// <summary>Gets whether the cgroup is frozen.</summary>
    /// <remarks>
    /// This getter keeps a plain <see cref="bool"/>: the freezer needs Linux 5.2+, and a kernel without a freezer
    /// cannot have frozen the cgroup, so its absence is a correct <see langword="false"/> rather than a missing value.
    /// </remarks>
    public bool IsFrozen()
    {
        var events = ReadFileOrNull("cgroup.events");
        if (events is null)
            return false;

        foreach (var line in events.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is 2 && parts[0] is "frozen")
            {
                return parts[1] is "1";
            }
        }

        return false;
    }

    #endregion

    #region Kill

    /// <summary>Kills all processes in this cgroup and its descendants.</summary>
    public void Kill()
    {
        WriteFile("cgroup.kill", "1");
    }

    #endregion

    #region Helper Methods

    /// <summary>Ensures a caller-provided value is a single path segment, so it cannot escape the cgroup hierarchy.</summary>
    /// <param name="value">The value to validate.</param>
    /// <param name="paramName">The name of the parameter being validated.</param>
    /// <exception cref="ArgumentException">The value is empty, is a relative path segment, or contains a directory separator.</exception>
    internal static void ValidateSegment(string value, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);

        if (value is "." or ".." || value.AsSpan().ContainsAny('/', '\0'))
            throw new ArgumentException($"'{value}' must be a single path segment and cannot be '.', '..', or contain '/'", paramName);
    }

    /// <summary>Checks that this cgroup is a folder of a cgroups v2 file system, so an ordinary folder is not used as a cgroup that has no effect.</summary>
    private void EnsureIsCGroupV2()
    {
        try
        {
            _ = File.GetAttributes(System.IO.Path.Combine(_path, ControllersFileName));
        }
        catch (FileNotFoundException ex)
        {
            throw new PlatformNotSupportedException($"'{_path}' is not a cgroups v2 control group: it has no '{ControllersFileName}' file. The cgroups v2 file system must be mounted at '{CGroupV2MountPoint}'; cgroups v1 is not supported.", ex);
        }
    }

    /// <summary>Reads an interface file that must exist.</summary>
    /// <param name="fileName">The name of the interface file.</param>
    /// <exception cref="FileNotFoundException">The interface file does not exist.</exception>
    /// <exception cref="DirectoryNotFoundException">The cgroup does not exist.</exception>
    private string ReadFile(string fileName)
    {
        return File.ReadAllText(System.IO.Path.Combine(_path, fileName));
    }

    /// <summary>Reads an interface file that may legitimately not exist, because its controller may not be enabled or its feature may not be supported.</summary>
    /// <param name="fileName">The name of the interface file.</param>
    /// <returns>The content of the interface file, or <see langword="null"/> when it does not exist.</returns>
    /// <exception cref="DirectoryNotFoundException">The cgroup does not exist. A missing cgroup is not a missing interface file: it means this instance is stale.</exception>
    private string? ReadFileOrNull(string fileName)
    {
        try
        {
            return File.ReadAllText(System.IO.Path.Combine(_path, fileName));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Reads an interface file holding a single limit, where "max" means unlimited.</summary>
    /// <param name="fileName">The name of the interface file.</param>
    private CGroupValue<long> ReadLimit(string fileName) => ParseLimit(ReadFileOrNull(fileName));

    /// <summary>Reads an interface file holding a single number.</summary>
    /// <param name="fileName">The name of the interface file.</param>
    private CGroupValue<long> ReadCount(string fileName) => ParseInt64(ReadFileOrNull(fileName));

    /// <summary>Parses the content of an interface file holding a single limit, where "max" means unlimited.</summary>
    /// <param name="content">The content of the interface file, or <see langword="null"/> when it does not exist.</param>
    internal static CGroupValue<long> ParseLimit(string? content)
    {
        if (content is null)
            return CGroupValue<long>.Unavailable();

        content = content.Trim();
        if (content.Equals("max", StringComparison.OrdinalIgnoreCase))
            return CGroupValue<long>.NotConfigured(content);

        if (long.TryParse(content, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return CGroupValue<long>.Configured(value, content);

        return CGroupValue<long>.Invalid(content);
    }

    /// <summary>Parses the content of an interface file holding a memory protection, where "max" means that all the memory is protected.</summary>
    /// <param name="content">The content of the interface file, or <see langword="null"/> when it does not exist.</param>
    internal static CGroupValue<long> ParseMemoryProtection(string? content)
    {
        var value = ParseLimit(content);
        if (value.State is CGroupValueState.NotConfigured)
            return CGroupValue<long>.Configured(long.MaxValue, value.RawValue!);

        return value;
    }

    /// <summary>Parses the content of an interface file holding one process or thread ID per line.</summary>
    /// <param name="content">The content of the interface file.</param>
    internal static List<int> ParseIds(string content)
    {
        var result = new List<int>();
        foreach (var line in content.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(line, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            {
                result.Add(id);
            }
        }

        return result;
    }

    /// <summary>Parses the content of an interface file holding a single number.</summary>
    /// <param name="content">The content of the interface file, or <see langword="null"/> when it does not exist.</param>
    internal static CGroupValue<long> ParseInt64(string? content)
    {
        if (content is null)
            return CGroupValue<long>.Unavailable();

        content = content.Trim();
        if (long.TryParse(content, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return CGroupValue<long>.Configured(value, content);

        return CGroupValue<long>.Invalid(content);
    }

    /// <summary>Parses the content of an interface file holding a single number.</summary>
    /// <param name="content">The content of the interface file, or <see langword="null"/> when it does not exist.</param>
    internal static CGroupValue<int> ParseInt32(string? content)
    {
        if (content is null)
            return CGroupValue<int>.Unavailable();

        content = content.Trim();
        if (int.TryParse(content, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return CGroupValue<int>.Configured(value, content);

        return CGroupValue<int>.Invalid(content);
    }

    /// <summary>Parses the content of the <c>cpu.max</c> interface file.</summary>
    /// <param name="content">The content of the interface file, or <see langword="null"/> when it does not exist.</param>
    internal static CGroupValue<CpuMax> ParseCpuMax(string? content)
    {
        if (content is null)
            return CGroupValue<CpuMax>.Unavailable();

        content = content.Trim();
        var parts = content.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is not 2 || !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var period))
            return CGroupValue<CpuMax>.Invalid(content);

        if (parts[0].Equals("max", StringComparison.OrdinalIgnoreCase))
            return CGroupValue<CpuMax>.Configured(new CpuMax(MaxMicroseconds: null, period), content);

        if (long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var max))
            return CGroupValue<CpuMax>.Configured(new CpuMax(max, period), content);

        return CGroupValue<CpuMax>.Invalid(content);
    }

    /// <summary>Writes an interface file, which must exist.</summary>
    /// <param name="fileName">The name of the interface file.</param>
    /// <param name="content">The content to write.</param>
    /// <exception cref="FileNotFoundException">The interface file does not exist.</exception>
    /// <exception cref="DirectoryNotFoundException">The cgroup does not exist.</exception>
    private void WriteFile(string fileName, string content)
    {
        // The kernel creates the interface files. FileMode.Open never does, contrary to File.WriteAllText: outside of a
        // cgroups v2 file system, writing a limit to a new regular file would succeed and limit nothing.
        using var handle = File.OpenHandle(System.IO.Path.Combine(_path, fileName), FileMode.Open, FileAccess.Write, FileShare.Read);

        // cgroup interface files are only updated by a write(2), and an empty content would issue none. Appending a
        // newline (what 'echo' does) keeps clearing a setting from silently doing nothing.
        RandomAccess.Write(handle, Encoding.UTF8.GetBytes(content + "\n"), fileOffset: 0);
    }

    #endregion

    #region Statistics

    /// <summary>Gets CPU statistics for this cgroup.</summary>
    /// <returns>The statistics. The value is never <see cref="CGroupValueState.NotConfigured"/> nor <see cref="CGroupValueState.Invalid"/>: keys this library does not know are ignored.</returns>
    public CGroupValue<CpuStat> GetCpuStat()
    {
        var content = ReadFileOrNull("cpu.stat");
        if (content is null)
            return CGroupValue<CpuStat>.Unavailable();

        return CGroupValue<CpuStat>.Configured(CpuStat.Parse(content), content.Trim());
    }

    /// <summary>Gets memory statistics for this cgroup.</summary>
    /// <returns>The statistics. The value is never <see cref="CGroupValueState.NotConfigured"/> nor <see cref="CGroupValueState.Invalid"/>: keys this library does not know are ignored.</returns>
    public CGroupValue<MemoryStat> GetMemoryStat()
    {
        var content = ReadFileOrNull("memory.stat");
        if (content is null)
            return CGroupValue<MemoryStat>.Unavailable();

        return CGroupValue<MemoryStat>.Configured(MemoryStat.Parse(content), content.Trim());
    }

    #endregion

    /// <summary>Returns a string representation of this cgroup.</summary>
    public override string ToString() => _path;
}
