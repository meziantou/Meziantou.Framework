using System.Collections.Immutable;
using System.Diagnostics;
using Meziantou.Framework.Diagnostics.ContextSnapshot.Internals;

namespace Meziantou.Framework.Diagnostics.ContextSnapshot;

/// <summary>Represents a snapshot of a process including ID, name, memory usage, processor time, and loaded modules.</summary>
public class ProcessSnapshot
{
    internal ProcessSnapshot(Process process)
    {
        // Each member is read on its own, so that one that cannot be read does not lose the others
        Id = Utils.SafeGet(() => process.Id);
        ProcessName = Utils.SafeGet(() => process.ProcessName) ?? "";
        StartTime = Utils.SafeGet(() => process.StartTime);

        MainModule = Utils.SafeGet(() => process.MainModule is { } mainModule ? new ProcessModuleSnapshot(mainModule) : null);
        Modules = Utils.SafeGet<ImmutableArray<ProcessModuleSnapshot>?>(() => process.Modules.Cast<ProcessModule>().Select(module => new ProcessModuleSnapshot(module)).ToImmutableArray()) ?? [];

        UserProcessorTime = Utils.SafeGet(() => process.UserProcessorTime);
        TotalProcessorTime = Utils.SafeGet(() => process.TotalProcessorTime);
        PrivilegedProcessorTime = Utils.SafeGet(() => process.PrivilegedProcessorTime);

        HandleCount = Utils.SafeGet(() => process.HandleCount);

        WorkingSet64 = Utils.SafeGet(() => process.WorkingSet64);
        VirtualMemorySize64 = Utils.SafeGet(() => process.VirtualMemorySize64);
        PrivateMemorySize64 = Utils.SafeGet(() => process.PrivateMemorySize64);
        PagedMemorySize64 = Utils.SafeGet(() => process.PagedMemorySize64);
        PagedSystemMemorySize64 = Utils.SafeGet(() => process.PagedSystemMemorySize64);
        NonpagedSystemMemorySize64 = Utils.SafeGet(() => process.NonpagedSystemMemorySize64);

        PeakWorkingSet64 = Utils.SafeGet(() => process.PeakWorkingSet64);
        PeakVirtualMemorySize64 = Utils.SafeGet(() => process.PeakVirtualMemorySize64);
        PeakPagedMemorySize64 = Utils.SafeGet(() => process.PeakPagedMemorySize64);
        PriorityClass = Utils.SafeGet(() => process.PriorityClass);
    }

    public int Id { get; }
    public string ProcessName { get; }
    public DateTime StartTime { get; }
    public ProcessModuleSnapshot? MainModule { get; }
    public ImmutableArray<ProcessModuleSnapshot> Modules { get; }
    public TimeSpan UserProcessorTime { get; }
    public TimeSpan TotalProcessorTime { get; }
    public TimeSpan PrivilegedProcessorTime { get; }
    public int HandleCount { get; }
    public long WorkingSet64 { get; }
    public long VirtualMemorySize64 { get; }
    public long PrivateMemorySize64 { get; }
    public long PagedMemorySize64 { get; }
    public long PagedSystemMemorySize64 { get; }
    public long NonpagedSystemMemorySize64 { get; }
    public long PeakWorkingSet64 { get; }
    public long PeakVirtualMemorySize64 { get; }
    public long PeakPagedMemorySize64 { get; }
    public ProcessPriorityClass PriorityClass { get; }
}
