namespace Meziantou.Framework.Diagnostics.ContextSnapshot.Internals;

/// <summary>
/// The processor and core counts from the <c>/sys/devices/system/cpu/cpu*/topology</c> pseudo-files, for the
/// architectures whose <c>/proc/cpuinfo</c> does not have them.
/// Linux only.
/// </summary>
internal sealed class CpuTopology(int? physicalProcessorCount, int? physicalCoreCount, int? logicalCoreCount)
{
    public int? PhysicalProcessorCount { get; } = physicalProcessorCount;
    public int? PhysicalCoreCount { get; } = physicalCoreCount;
    public int? LogicalCoreCount { get; } = logicalCoreCount;

    /// <param name="cpuDirectory">The directory that has one <c>cpu&lt;number&gt;</c> directory per logical core.</param>
    internal static CpuTopology? Read(string cpuDirectory)
    {
        // Each file lists the logical cores of the same processor or of the same core. The identifiers (physical_package_id,
        // core_id) are not used: they can be -1, and the same core_id is used in several clusters of a processor.
        var processors = new HashSet<string>(StringComparer.Ordinal);
        var cores = new HashSet<string>(StringComparer.Ordinal);
        var logicalCoreCount = 0;
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(cpuDirectory, "cpu*"))
            {
                // The other directories are not cores: cpufreq, cpuidle
                if (!int.TryParse(Path.GetFileName(directory.AsSpan())["cpu".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    continue;

                // A core that is offline has no topology
                var topologyDirectory = Path.Combine(directory, "topology");
                if (!Directory.Exists(topologyDirectory))
                    continue;

                logicalCoreCount++;

                // The second name is the one of the kernels before 5.3
                AddValue(processors, topologyDirectory, "package_cpus_list", "core_siblings_list");
                AddValue(cores, topologyDirectory, "core_cpus_list", "thread_siblings_list");
            }
        }
        catch (Exception)
        {
            return null;
        }

        return new CpuTopology(ToCount(processors.Count), ToCount(cores.Count), ToCount(logicalCoreCount));

        static int? ToCount(int value) => value > 0 ? value : null;

        static void AddValue(HashSet<string> values, string directory, string fileName, string legacyFileName)
        {
            var value = ReadValue(Path.Combine(directory, fileName)) ?? ReadValue(Path.Combine(directory, legacyFileName));
            if (value is not null)
            {
                values.Add(value);
            }
        }

        static string? ReadValue(string path)
        {
            var value = Utils.SafeGet(() => File.ReadAllText(path))?.Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }
    }
}
