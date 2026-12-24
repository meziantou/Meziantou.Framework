namespace Meziantou.Framework.Diagnostics.ContextSnapshot.Internals;

internal sealed class CpuInfo
{
    public string? ProcessorName { get; }
    public int? PhysicalProcessorCount { get; }
    public int? PhysicalCoreCount { get; }
    public int? LogicalCoreCount { get; }
    public Frequency? NominalFrequency { get; }
    public Frequency? MinFrequency { get; }
    public Frequency? MaxFrequency { get; }

    public CpuInfo(string? processorName,
                   int? physicalProcessorCount,
                   int? physicalCoreCount,
                   int? logicalCoreCount,
                   Frequency? nominalFrequency,
                   Frequency? minFrequency,
                   Frequency? maxFrequency)
    {
        ProcessorName = processorName;
        PhysicalProcessorCount = physicalProcessorCount;
        PhysicalCoreCount = physicalCoreCount;
        LogicalCoreCount = logicalCoreCount;
        NominalFrequency = nominalFrequency;
        MinFrequency = minFrequency;
        MaxFrequency = maxFrequency;
    }

    /// <summary>Gets the same information, with the counts of the topology in place of the missing ones.</summary>
    internal CpuInfo WithMissingCounts(CpuTopology topology)
    {
        return new CpuInfo(
            ProcessorName,
            PhysicalProcessorCount ?? topology.PhysicalProcessorCount,
            PhysicalCoreCount ?? topology.PhysicalCoreCount,
            LogicalCoreCount ?? topology.LogicalCoreCount,
            NominalFrequency,
            MinFrequency,
            MaxFrequency);
    }
}
