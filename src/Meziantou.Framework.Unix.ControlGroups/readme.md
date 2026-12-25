# Meziantou.Framework.Unix.ControlGroups

A .NET library for managing Linux Control Groups v2 (cgroups v2).

## Features

- Create, delete, and manage cgroup hierarchies
- Add/remove processes and threads to/from cgroups
- Configure resource limits:
  - **CPU**: Weight-based scheduling, bandwidth limits
  - **Memory**: Hard limits, soft limits, protection levels, swap control
  - **IO**: Weight-based scheduling, bandwidth/IOPS limits per device
  - **PIDs**: Limit number of processes
  - **Cpuset**: CPU and memory node affinity
- Freeze/unfreeze processes in a cgroup
- Kill all processes in a cgroup
- Read statistics (CPU usage, memory usage, etc.)
- Enable/disable controllers per cgroup

## Requirements

- Linux kernel 4.5+ with cgroup v2 enabled. Some APIs need a newer kernel: `AssociateThread`/`GetThreads` need 4.14, `Freeze`/`Unfreeze`/`IsFrozen` need 5.2, and `Kill` needs 5.14. The set of keys reported by `GetMemoryStat` also varies by version — for example `swapcached` needs 5.13 and `kernel` needs 6.0 — and `MemoryStat` reports `null` for anything the running kernel does not emit.
- cgroup v2 filesystem mounted at `/sys/fs/cgroup` (default on most modern distributions)
- Appropriate permissions to manage cgroups

## Usage

The types are in the `Meziantou.Framework.Unix.ControlGroups` namespace, and are only supported on Linux. The sections below continue each other: they use the `root`, `myGroup`, and `subGroup` variables of the first one.

### Basic Operations

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_BasicOperations;format=md-fenced-code-block;dedent=true -->
```csharp
// Get the root cgroup
var root = CGroup2.Root;

// Create a new cgroup
var myGroup = root.CreateOrGetChild("myapp");

// Add the current process to the cgroup
myGroup.AssociateProcess(Environment.ProcessId);

// Create nested cgroups
var subGroup = myGroup.CreateOrGetChild("worker1");
```
<!-- endref -->

### CPU Control

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_CpuControl;format=md-fenced-code-block;dedent=true -->
```csharp
// Enable the CPU controller for the children of the root cgroup, which is where myGroup lives.
// Controllers are always enabled on the PARENT, never on the cgroup being limited.
root.SetControllers("cpu");

// Set CPU weight (relative share, 1-10000, default 100)
myGroup.SetCpuWeight(200); // 2x the default share

// Set CPU bandwidth limit (max 50% of 1 CPU)
myGroup.SetCpuMax(50_000, 100_000); // 50ms per 100ms period

// Remove limit
myGroup.RemoveCpuMax();

// Get CPU statistics
if (myGroup.GetCpuStat().TryGetValue(out var cpuStat))
{
    Console.WriteLine($"CPU Usage: {cpuStat.UsageMicroseconds} μs");
    Console.WriteLine($"User time: {cpuStat.UserMicroseconds} μs");
    Console.WriteLine($"System time: {cpuStat.SystemMicroseconds} μs");
}
```
<!-- endref -->

### Memory Control

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_MemoryControl;format=md-fenced-code-block;dedent=true -->
```csharp
// Enable the memory controller on the parent (see the note in "CPU Control")
root.SetControllers("memory");

// Set hard memory limit (1 GB)
myGroup.SetMemoryMax(1024L * 1024 * 1024);

// Set soft limit (throttling starts at 512 MB)
myGroup.SetMemoryHigh(512L * 1024 * 1024);

// Set memory protection (best-effort, prevents reclaim below 256 MB)
myGroup.SetMemoryLow(256L * 1024 * 1024);

// Set swap limit
myGroup.SetSwapMax(512L * 1024 * 1024);

// Get current memory usage
var currentMemory = myGroup.GetMemoryCurrent();
Console.WriteLine($"Current memory usage: {currentMemory.Value} bytes");

// Get the hard limit. null means "unlimited"; "not enabled" and "unlimited" are different answers
var max = myGroup.GetMemoryMax();
Console.WriteLine(max.State switch
{
    CGroupValueState.Configured => $"Limited to {max.Value} bytes",
    CGroupValueState.NotConfigured => "No memory limit",
    CGroupValueState.Unavailable => "The memory controller is not enabled on the parent cgroup",
    _ => $"Unexpected memory.max content: '{max.RawValue}'",
});

// Get detailed memory statistics
if (myGroup.GetMemoryStat().TryGetValue(out var memoryStat))
{
    Console.WriteLine($"Anonymous memory: {memoryStat.Anon} bytes");
    Console.WriteLine($"File cache: {memoryStat.File} bytes");
    Console.WriteLine($"Page faults: {memoryStat.PageFault}");
}
```
<!-- endref -->

### IO Control

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_IoControl;format=md-fenced-code-block;dedent=true -->
```csharp
// Enable the IO controller on the parent
root.SetControllers("io");

// Set default IO weight
myGroup.SetDefaultIoWeight(200);

// Set IO weight for specific device (major:minor = 8:0 for /dev/sda)
myGroup.SetIoWeight(8, 0, 300);

// Set IO bandwidth limits (10 MB/s read, 5 MB/s write)
myGroup.SetIoMax(
    major: 8,
    minor: 0,
    readBytesPerSecond: 10 * 1024 * 1024,
    writeBytesPerSecond: 5 * 1024 * 1024);

// Set IOPS limits
myGroup.SetIoMax(
    major: 8,
    minor: 0,
    readIopsPerSecond: 1000,
    writeIopsPerSecond: 500);

// Remove limits
myGroup.RemoveIoMax(8, 0);
```
<!-- endref -->

### PID Control

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_PidControl;format=md-fenced-code-block;dedent=true -->
```csharp
// Enable the PIDs controller on the parent
root.SetControllers("pids");

// Limit to 100 processes
myGroup.SetPidsMax(100);

// Get current number of processes
var currentPids = myGroup.GetPidsCurrent();
Console.WriteLine($"Current processes: {currentPids.Value}");

// Get limit (GetValueOrDefault avoids handling every state when a fallback is good enough)
var maxPids = myGroup.GetPidsMax();
Console.WriteLine($"Max processes: {maxPids.GetValueOrDefault(long.MaxValue)}");
```
<!-- endref -->

### CPU Affinity (Cpuset)

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_Cpuset;format=md-fenced-code-block;dedent=true -->
```csharp
// Enable the cpuset controller on the parent
root.SetControllers("cpuset");

// Restrict to CPUs 0, 1, 2
myGroup.SetCpusetCpus(0, 1, 2);

// Or use range format
myGroup.SetCpusetCpusRaw("0-2,4,6-8");

// Restrict to memory nodes 0 and 1
myGroup.SetCpusetMems(0, 1);

// Get effective CPUs (actually granted)
var effectiveCpus = myGroup.GetCpusetCpusEffective();
Console.WriteLine($"Effective CPUs: {string.Join(", ", effectiveCpus.GetValueOrDefault([]))}");

// Set partition type
myGroup.SetCpusetPartition("isolated");
```
<!-- endref -->

### HugeTLB Control

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_HugeTlb;format=md-fenced-code-block;dedent=true -->
```csharp
// Enable hugetlb controller (if available)
// Note: HugeTLB support depends on kernel configuration

// Set HugeTLB limit for 2MB pages
myGroup.SetHugeTlbMax("2MB", 100 * 1024 * 1024); // 100 MB

// Get current HugeTLB usage. Unavailable when the kernel does not provide this page size
var current = myGroup.GetHugeTlbCurrent("2MB");
if (current.IsConfigured)
{
    Console.WriteLine($"Current 2MB HugeTLB usage: {current.Value} bytes");
}

// Get limit hit count
var limitHits = myGroup.GetHugeTlbEventsMax("2MB");
Console.WriteLine($"HugeTLB limit hits: {limitHits.GetValueOrDefault(0)}");
```
<!-- endref -->

### Process Management

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_ProcessManagement;format=md-fenced-code-block;dedent=true -->
```csharp
// Associate a process
using var process = Process.Start("myapp");
myGroup.AssociateProcess(process);

// Or by PID
myGroup.AssociateProcess(1234);

// Add a thread by TID
myGroup.AssociateThread(5678);

// Get all processes in the cgroup
foreach (var pid in myGroup.GetProcesses())
{
    Console.WriteLine($"Process: {pid}");
}

// Get all threads
foreach (var tid in myGroup.GetThreads())
{
    Console.WriteLine($"Thread: {tid}");
}
```
<!-- endref -->

### Freezer

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_Freezer;format=md-fenced-code-block;dedent=true -->
```csharp
// Freeze all processes (SIGSTOP)
myGroup.Freeze();

// Check if frozen
if (myGroup.IsFrozen())
{
    Console.WriteLine("Cgroup is frozen");
}

// Unfreeze
myGroup.Unfreeze();
```
<!-- endref -->

### Kill All Processes

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_Kill;format=md-fenced-code-block;dedent=true -->
```csharp
// Kill all processes in the cgroup (SIGKILL)
myGroup.Kill();
```
<!-- endref -->

### Controller Management

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_ControllerManagement;format=md-fenced-code-block;dedent=true -->
```csharp
// Get available controllers
var available = myGroup.GetAvailableControllers();
Console.WriteLine($"Available: {string.Join(", ", available)}");

// Get enabled controllers
var enabled = myGroup.GetEnabledControllers();
Console.WriteLine($"Enabled: {string.Join(", ", enabled)}");

// Enable multiple controllers at once for myGroup's children
myGroup.SetControllers("cpu", "memory", "io");

// Disable a controller
// Prefixing a controller name with '-' disables that controller. For example, "-io" disables the IO controller.
myGroup.SetControllers("-io");
```
<!-- endref -->

### Cleanup

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_Cleanup;format=md-fenced-code-block;dedent=true -->
```csharp
// Delete a cgroup (must be empty - no processes, no child cgroups)
subGroup.Delete();
myGroup.Delete();
```
<!-- endref -->

## Important Notes

1. **Permissions**: Managing cgroups typically requires root privileges or appropriate capabilities.

2. **Controllers are enabled on the parent**: `SetControllers` writes to `cgroup.subtree_control`, which enables controllers for a cgroup's **children**. To limit `myGroup`, enable the controller on `myGroup.Parent`. Calling `myGroup.SetControllers("cpu")` makes `cpu.*` files appear in `myGroup`'s children, not in `myGroup` itself.

3. **No Internal Process Constraint**: Non-root cgroups can only enable controllers if they don't contain any processes. Move processes to leaf cgroups first.

4. **Hierarchical**: Resource limits are hierarchical. A child cgroup can't use more resources than its parent allows.

5. **Culture Invariant**: All number parsing and formatting use `CultureInfo.InvariantCulture` for consistency.

6. **cgroup v2 Only**: This library only supports cgroup v2. `CreateOrGetChild` throws `PlatformNotSupportedException` when the parent is not a cgroup v2 folder, for instance on a machine that uses cgroup v1. For systems still using cgroup v1, consider upgrading or use v1-specific tools.

7. **Error Handling**: File operations may throw `IOException`, `UnauthorizedAccessException`, `FileNotFoundException`, or `DirectoryNotFoundException`. Handle these appropriately. Setting a limit whose controller is not enabled on the parent cgroup throws `FileNotFoundException`: the library never creates an interface file. Reading a cgroup, or creating a child of a cgroup, that no longer exists throws `DirectoryNotFoundException` rather than reporting an absent value, so a stale `CGroup2` instance does not look like a healthy cgroup without controllers.

8. **Reading values**: getters that read a single interface file return `CGroupValue<T>` instead of a nullable value, because "the controller is not enabled" and "there is no limit" are different answers and a caller deciding whether to apply its own limit must not confuse them:

   | `State` | meaning |
   |---|---|
   | `Configured` | the file holds a value, available through `Value` |
   | `NotConfigured` | the file holds no limit (usually `max`) |
   | `Unavailable` | the file does not exist: the controller is not enabled on the parent cgroup, or the kernel does not support the feature |
   | `Invalid` | the file holds content this library does not understand; `RawValue` keeps it for diagnostics |

   Use `switch` over `State` when the cases differ, `TryGetValue` when only a value matters, and `GetValueOrDefault(fallback)` when a fallback is good enough. `Value` throws `InvalidOperationException` when there is no value. Two values are equal when they have the same `State` and `RawValue`, so `==` tells whether a file changed between two readings.

## Example: Complete Application Resource Limiting

`Process` is in the `System.Diagnostics` namespace.

<!-- ref:../../samples/Meziantou.Framework.Unix.ControlGroups.Samples/ReadmeExamples.cs;region=CGroup2_CompleteExample;format=md-fenced-code-block;dedent=true -->
```csharp
// Create a cgroup for the application
var appGroup = CGroup2.Root.CreateOrGetChild("myapp");

// Enable controllers on the parent so they apply to appGroup
CGroup2.Root.SetControllers("cpu", "memory", "io", "pids");

// Configure limits
appGroup.SetCpuWeight(100);       // Normal priority
appGroup.SetCpuMax(200_000, 100_000);    // Max 2 CPUs
appGroup.SetMemoryMax(2L * 1024 * 1024 * 1024); // 2 GB
appGroup.SetMemoryHigh(1536L * 1024 * 1024); // Start throttling at 1.5 GB
appGroup.SetPidsMax(200);       // Max 200 processes

// Start your application
var process = Process.Start("myapp");
appGroup.AssociateProcess(process);

// Monitor
while (!process.HasExited)
{
    var cpuStat = appGroup.GetCpuStat();
    var memCurrent = appGroup.GetMemoryCurrent();
    var pidsCurrent = appGroup.GetPidsCurrent();

    Console.WriteLine($"CPU: {cpuStat.Value.UsageMicroseconds} μs");
    Console.WriteLine($"Memory: {memCurrent.Value / (1024.0 * 1024):F2} MB");
    Console.WriteLine($"Processes: {pidsCurrent.Value}");

    await Task.Delay(1000);
}

// Cleanup
appGroup.Delete();
```
<!-- endref -->

## References

- [Linux Kernel cgroup v2 Documentation](https://www.kernel.org/doc/html/latest/admin-guide/cgroup-v2.html)
- [Red Hat: Introduction to Control Groups (cgroups) v2](https://www.redhat.com/sysadmin/cgroups-part-one)
