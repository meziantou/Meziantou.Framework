namespace Meziantou.Framework.Unix.ControlGroups;

public sealed partial class CGroup2
{
    // Linux supports at most 8192 CPUs and 1024 memory nodes, so a longer list is not one the kernel writes
    private const int MaxCpuListLength = 65536;

    /// <summary>Sets the CPUs that tasks in this cgroup can use.</summary>
    /// <param name="cpus">Array of CPU numbers (e.g., [0, 1, 2] for CPUs 0-2).</param>
    public void SetCpusetCpus(params ReadOnlySpan<int> cpus)
    {
        if (cpus.Length == 0)
        {
            SetCpusetCpusRaw("");
            return;
        }

        var ranges = ConvertToRanges(cpus);
        SetCpusetCpusRaw(ranges);
    }

    /// <summary>Sets the CPUs using a raw format string (e.g., "0-3,6,8-10").</summary>
    /// <param name="cpuList">CPU list in cgroup format.</param>
    public void SetCpusetCpusRaw(string cpuList)
    {
        WriteFile("cpuset.cpus", cpuList);
    }

    /// <summary>Gets the CPUs that tasks in this cgroup can use.</summary>
    /// <returns>The CPU numbers, or an empty array when the cgroup inherits the CPUs of its parent.</returns>
    public CGroupValue<int[]> GetCpusetCpus() => ParseCpuListValue(ReadFileOrNull("cpuset.cpus"));

    /// <summary>Gets the effective CPUs (actually granted by parent).</summary>
    /// <returns>The CPU numbers.</returns>
    public CGroupValue<int[]> GetCpusetCpusEffective() => ParseCpuListValue(ReadFileOrNull("cpuset.cpus.effective"));

    /// <summary>Sets the memory nodes that tasks in this cgroup can use.</summary>
    /// <param name="nodes">Array of memory node numbers.</param>
    public void SetCpusetMems(params ReadOnlySpan<int> nodes)
    {
        if (nodes.Length == 0)
        {
            SetCpusetMemsRaw("");
            return;
        }

        var ranges = ConvertToRanges(nodes);
        SetCpusetMemsRaw(ranges);
    }

    /// <summary>Sets the memory nodes using a raw format string.</summary>
    /// <param name="nodeList">Memory node list in cgroup format.</param>
    public void SetCpusetMemsRaw(string nodeList)
    {
        WriteFile("cpuset.mems", nodeList);
    }

    /// <summary>Gets the memory nodes that tasks in this cgroup can use.</summary>
    /// <returns>The memory node numbers, or an empty array when the cgroup inherits the memory nodes of its parent.</returns>
    public CGroupValue<int[]> GetCpusetMems() => ParseCpuListValue(ReadFileOrNull("cpuset.mems"));

    /// <summary>Gets the effective memory nodes (actually granted by parent).</summary>
    /// <returns>The memory node numbers.</returns>
    public CGroupValue<int[]> GetCpusetMemsEffective() => ParseCpuListValue(ReadFileOrNull("cpuset.mems.effective"));

    /// <summary>Sets the cpuset partition type.</summary>
    /// <param name="partitionType">The partition type ("member", "root", or "isolated").</param>
    public void SetCpusetPartition(string partitionType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionType);

        WriteFile("cpuset.cpus.partition", partitionType);
    }

    /// <summary>Gets the cpuset partition type.</summary>
    /// <returns>The partition type ("member", "root", "isolated", or a value reporting an invalid partition).</returns>
    public CGroupValue<string> GetCpusetPartition()
    {
        var content = ReadFileOrNull("cpuset.cpus.partition");
        if (content is null)
            return CGroupValue<string>.Unavailable();

        content = content.Trim();
        if (content.Length is 0)
            return CGroupValue<string>.Invalid(content);

        return CGroupValue<string>.Configured(content, content);
    }

    /// <summary>Parses the content of an interface file holding a cgroup list, such as "0-3,6,8-10".</summary>
    /// <param name="content">The content of the interface file, or <see langword="null"/> when it does not exist.</param>
    /// <remarks>An empty file means the cgroup inherits from its parent, which is a value rather than an absent one.</remarks>
    internal static CGroupValue<int[]> ParseCpuListValue(string? content)
    {
        if (content is null)
            return CGroupValue<int[]>.Unavailable();

        content = content.Trim();
        if (TryParseCpuList(content, out var numbers))
            return CGroupValue<int[]>.Configured(numbers, content);

        return CGroupValue<int[]>.Invalid(content);
    }

    internal static string ConvertToRanges(ReadOnlySpan<int> numbers)
    {
        if (numbers.IsEmpty)
            return "";

        var orderedNumbers = numbers.ToArray();
        Array.Sort(orderedNumbers);
        var sb = new StringBuilder();
        var rangeStart = orderedNumbers[0];
        var rangeEnd = orderedNumbers[0];

        for (var i = 1; i < orderedNumbers.Length; i++)
        {
            if (orderedNumbers[i] == rangeEnd + 1)
            {
                rangeEnd = orderedNumbers[i];
            }
            else
            {
                AppendRange(sb, rangeStart, rangeEnd);
                rangeStart = orderedNumbers[i];
                rangeEnd = orderedNumbers[i];
            }
        }

        AppendRange(sb, rangeStart, rangeEnd);
        return sb.ToString();
    }

    private static void AppendRange(StringBuilder sb, int start, int end)
    {
        if (sb.Length > 0)
            sb.Append(',');

        if (start == end)
        {
            sb.Append(start.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            sb.Append(start.ToString(CultureInfo.InvariantCulture));
            sb.Append('-');
            sb.Append(end.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Parses a cgroup list, such as "0-3,6,8-10". An empty text is an empty list.</summary>
    /// <param name="cpuList">The list to parse.</param>
    /// <param name="numbers">The numbers of the list, in the order of the text.</param>
    /// <returns><see langword="false"/> when the text is malformed, or has more numbers than a list of the kernel can have.</returns>
    internal static bool TryParseCpuList(string cpuList, [NotNullWhen(returnValue: true)] out int[]? numbers)
    {
        numbers = null;
        if (cpuList.Length is 0)
        {
            numbers = [];
            return true;
        }

        var result = new List<int>();
        foreach (var part in cpuList.Split(','))
        {
            var separatorIndex = part.IndexOf('-', StringComparison.Ordinal);
            var startText = separatorIndex < 0 ? part : part.AsSpan(0, separatorIndex);
            if (!int.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out var start))
                return false;

            var end = start;
            if (separatorIndex >= 0 && !int.TryParse(part.AsSpan(separatorIndex + 1), NumberStyles.None, CultureInfo.InvariantCulture, out end))
                return false;

            // Neither number is negative, so the subtraction does not overflow
            if (end < start || end - start >= MaxCpuListLength - result.Count)
                return false;

            var count = end - start + 1;
            for (var i = 0; i < count; i++)
            {
                result.Add(start + i);
            }
        }

        numbers = [.. result];
        return true;
    }
}
