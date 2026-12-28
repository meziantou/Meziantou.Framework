---
title: Job objects
description: Group processes in a Windows job object to terminate them together, limit their memory, CPU, IO and network, and read their usage.
---

A job object groups processes so Windows manages them as a unit: it applies limits to all of them, terminates them together, and accounts for their resources. The processes that a process of the job starts belong to the job too. [JobObject](cref:Meziantou.Framework.Win32.JobObject) from the `Meziantou.Framework.Win32.Jobs` package creates and configures job objects.

<InstallNuGetPackage Id="Meziantou.Framework.Win32.Jobs" />

## Terminate the child processes when the application exits

The most common use: start child processes, and make sure they never outlive the application, even when it crashes. Create a job with the [KillOnJobClose](cref:Meziantou.Framework.Win32.JobObjectLimitFlags.KillOnJobClose) flag, and assign the processes to it:

<!-- ref:../../tests/Meziantou.Framework.Win32.Jobs.Tests/JobObjectTests.cs;region=JobObject_KillOnJobClose;format=md-fenced-code-block;dedent=true -->
```csharp
using var job = new JobObject();
job.SetLimits(new JobObjectLimits
{
    Flags = JobObjectLimitFlags.KillOnJobClose,
});

// Start a child process and assign it to the job
using var childProcess = Process.Start(new ProcessStartInfo("ping", "127.0.0.1 -n 100") { CreateNoWindow = true })!;
job.AssignProcess(childProcess);

// Disposing the job terminates the child process
job.Dispose();
childProcess.WaitForExit();
```
<!-- endref -->

Windows terminates the processes of the job when the last handle to the job is closed: when the job is disposed, or when the process that created it exits for any reason, as Windows then closes its handles. Keep the [JobObject](cref:Meziantou.Framework.Win32.JobObject) alive for as long as the child processes must run.

A process started before its assignment can start its own children in the meantime, which do not belong to the job. To cover every descendant, assign the current process to the job before starting the children, as they then belong to the job from the start:

<!-- ref:../../samples/Meziantou.Framework.Win32.Jobs.Samples/ReadmeExamples.cs;region=JobObject_KillOnJobClose;format=md-fenced-code-block;dedent=true -->
```csharp
// Create the Job object and assign it to the current process
using var job = new JobObject();
job.SetLimits(new JobObjectLimits()
{
    Flags = JobObjectLimitFlags.DieOnUnhandledException |
            JobObjectLimitFlags.KillOnJobClose,
});

using var currentProcess = Process.GetCurrentProcess();
job.AssignProcess(currentProcess);

// Start a child process. This process will be terminated if the current process exits
// as the job has the flag KillOnJobClose.
using var process = Process.Start("child.exe");
process?.WaitForExit();
```
<!-- endref -->

[DieOnUnhandledException](cref:Meziantou.Framework.Win32.JobObjectLimitFlags.DieOnUnhandledException) stops Windows from showing the error dialog when a process of the job crashes: the process terminates instead.

## Limit the processes

[SetLimits](cref:Meziantou.Framework.Win32.JobObject.SetLimits) applies the limits of a [JobObjectLimits](cref:Meziantou.Framework.Win32.JobObjectLimits) to the job. A property left `null`, the default, sets no limit. Each call replaces all the limits of the previous call, so set them in a single call:

<!-- ref:../../tests/Meziantou.Framework.Win32.Jobs.Tests/JobObjectTests.cs;region=JobObject_CombineLimits;format=md-fenced-code-block;dedent=true -->
```csharp
using var job = new JobObject();

// SetLimits replaces every limit set by a previous call: set them all at once
job.SetLimits(new JobObjectLimits
{
    Flags = JobObjectLimitFlags.KillOnJobClose | JobObjectLimitFlags.DieOnUnhandledException,
    ActiveProcessLimit = 4,
    ProcessMemoryLimit = 512 * 1024 * 1024, // 512 MB per process
    PerProcessUserTimeLimit = TimeSpan.FromMinutes(5).Ticks,
});
```
<!-- endref -->

| Property | Limit |
| --- | --- |
| [Flags](cref:Meziantou.Framework.Win32.JobObjectLimits.Flags) | Options such as [KillOnJobClose](cref:Meziantou.Framework.Win32.JobObjectLimitFlags.KillOnJobClose), [DieOnUnhandledException](cref:Meziantou.Framework.Win32.JobObjectLimitFlags.DieOnUnhandledException), [BreakawayOk](cref:Meziantou.Framework.Win32.JobObjectLimitFlags.BreakawayOk) and [SilentBreakawayOk](cref:Meziantou.Framework.Win32.JobObjectLimitFlags.SilentBreakawayOk) (child processes can leave the job) |
| [ActiveProcessLimit](cref:Meziantou.Framework.Win32.JobObjectLimits.ActiveProcessLimit) | The number of processes that can run in the job at the same time. `0` is a limit of zero processes: assigning a process fails |
| [ProcessMemoryLimit](cref:Meziantou.Framework.Win32.JobObjectLimits.ProcessMemoryLimit), [JobMemoryLimit](cref:Meziantou.Framework.Win32.JobObjectLimits.JobMemoryLimit) | The virtual memory, in bytes, that each process or the whole job can commit |
| [MinimumWorkingSetSize](cref:Meziantou.Framework.Win32.JobObjectLimits.MinimumWorkingSetSize), [MaximumWorkingSetSize](cref:Meziantou.Framework.Win32.JobObjectLimits.MaximumWorkingSetSize) | The working set of each process, in bytes. Windows applies them only when both are set |
| [PerProcessUserTimeLimit](cref:Meziantou.Framework.Win32.JobObjectLimits.PerProcessUserTimeLimit), [PerJobUserTimeLimit](cref:Meziantou.Framework.Win32.JobObjectLimits.PerJobUserTimeLimit) | The user-mode CPU time, in 100-nanosecond ticks, as `TimeSpan.Ticks` returns |
| [Affinity](cref:Meziantou.Framework.Win32.JobObjectLimits.Affinity) | The processors the processes can run on |
| [PriorityClass](cref:Meziantou.Framework.Win32.JobObjectLimits.PriorityClass), [SchedulingClass](cref:Meziantou.Framework.Win32.JobObjectLimits.SchedulingClass) | The priority class and the scheduling class of the processes |

To change one limit and keep the others, such as limits that another component set, read them with [GetLimits](cref:Meziantou.Framework.Win32.JobObject.GetLimits), change them, and pass them to [SetLimits](cref:Meziantou.Framework.Win32.JobObject.SetLimits):

<!-- ref:../../tests/Meziantou.Framework.Win32.Jobs.Tests/JobObjectTests.cs;region=JobObject_AddLimit;format=md-fenced-code-block;dedent=true -->
```csharp
using var job = new JobObject();
job.SetLimits(new JobObjectLimits
{
    Flags = JobObjectLimitFlags.KillOnJobClose,
});

// SetLimits replaces every limit: read the current limits to add one to them
var limits = job.GetLimits();
limits.ActiveProcessLimit = 4;
job.SetLimits(limits);

limits = job.GetLimits();
Assert.Equal(JobObjectLimitFlags.KillOnJobClose, limits.Flags);
Assert.Equal(4u, limits.ActiveProcessLimit);
```
<!-- endref -->

A limit that the job does not have is `null` in the result, so [SetLimits](cref:Meziantou.Framework.Win32.JobObject.SetLimits) sets the same limits again.

A new [PerJobUserTimeLimit](cref:Meziantou.Framework.Win32.JobObjectLimits.PerJobUserTimeLimit) counts from the time of the call: Windows adds the user-mode time that the processes of the job have already used to it, and [GetLimits](cref:Meziantou.Framework.Win32.JobObject.GetLimits) returns the sum. [SetLimits](cref:Meziantou.Framework.Win32.JobObject.SetLimits) does not add that time again when the property still has the value that [GetLimits](cref:Meziantou.Framework.Win32.JobObject.GetLimits) read from the same [JobObject](cref:Meziantou.Framework.Win32.JobObject) instance: the job keeps its limit.

## Limit the CPU

The CPU rate is a number of cycles per 10,000: 2,000 is 20% of the CPU.

<!-- ref:../../tests/Meziantou.Framework.Win32.Jobs.Tests/JobObjectTests.cs;region=JobObject_CpuRate;format=md-fenced-code-block;dedent=true -->
```csharp
using var job = new JobObject();

// The rate is a number of cycles per 10,000: 2,000 is 20% of the CPU
job.SetCpuRateHardCap(2_000);

var cpuRate = job.GetCpuRateHardCap();
Assert.Equal(JobObjectCpuRateControlMode.HardCap, cpuRate.Mode);
Assert.Equal(2_000, cpuRate.Rate);

job.DisableCpuRateHardCap();
Assert.Equal(JobObjectCpuRateControlMode.Disabled, job.GetCpuRateHardCap().Mode);
```
<!-- endref -->

| Method | Policy |
| --- | --- |
| `SetCpuRateHardCap(rate)` | The job never uses more than the rate: once it reaches it, its threads wait for the next scheduling interval |
| `SetCpuRate(minRate, maxRate)` | The job is guaranteed `minRate` and limited to `maxRate` |
| `SetCpuRateWeight(weight)` | The job gets a share of the CPU relative to the other jobs, from 1 to 9. The default weight is 5 |
| [DisableCpuRateHardCap()](cref:Meziantou.Framework.Win32.JobObject.DisableCpuRateHardCap) | Removes the CPU limit |

The rates are between 1 and 10,000; other values throw an `ArgumentOutOfRangeException`. [GetCpuRateHardCap()](cref:Meziantou.Framework.Win32.JobObject.GetCpuRateHardCap) returns the active policy in [Mode](cref:Meziantou.Framework.Win32.JobObjectCpuHardCap.Mode). Only the properties of that policy are meaningful: [Rate](cref:Meziantou.Framework.Win32.JobObjectCpuHardCap.Rate) for [HardCap](cref:Meziantou.Framework.Win32.JobObjectCpuRateControlMode.HardCap), [Weight](cref:Meziantou.Framework.Win32.JobObjectCpuRateControlMode.Weight) for [Weight](cref:Meziantou.Framework.Win32.JobObjectCpuRateControlMode.Weight), [MinRate](cref:Meziantou.Framework.Win32.JobObjectCpuHardCap.MinRate) and [MaxRate](cref:Meziantou.Framework.Win32.JobObjectCpuHardCap.MaxRate) for [MinMaxRate](cref:Meziantou.Framework.Win32.JobObjectCpuRateControlMode.MinMaxRate).

## Limit the IO, the network and the UI

The other limits of the job each have their own method:

<!-- ref:../../samples/Meziantou.Framework.Win32.Jobs.Samples/JobObjectExamples.cs;region=JobObject_OtherLimits;format=md-fenced-code-block;dedent=true -->
```csharp
using var job = new JobObject();

// Disk IO: at most 100 operations per second
job.SetIoLimits(new JobIoRateLimits
{
    ControlFlags = JobIoRateFlags.Enable,
    MaxIops = 100,
});

// Outgoing network traffic: at most 1 MB per second
job.SetNetRateLimits(1_000_000);

// Prevent the processes from reading and writing the clipboard
job.SetUIRestrictions(JobObjectUILimit.ReadClipboard | JobObjectUILimit.WriteClipboard);
```
<!-- endref -->

- [SetIoLimits](cref:Meziantou.Framework.Win32.JobObject.SetIoLimits) limits the disk IO of the job, in operations per second ([MaxIops](cref:Meziantou.Framework.Win32.JobIoRateLimits.MaxIops)) or bytes per second ([MaxBandwidth](cref:Meziantou.Framework.Win32.JobIoRateLimits.MaxBandwidth)), and can reserve a minimum ([ReservationIops](cref:Meziantou.Framework.Win32.JobIoRateLimits.ReservationIops)). Set [ControlFlags](cref:Meziantou.Framework.Win32.JobIoRateLimits.ControlFlags) to [JobIoRateFlags.Enable](cref:Meziantou.Framework.Win32.JobIoRateFlags.Enable). [VolumeName](cref:Meziantou.Framework.Win32.JobIoRateLimits.VolumeName) restricts the policy to a volume. It requires Windows 10.
- [SetNetRateLimits](cref:Meziantou.Framework.Win32.JobObject.SetNetRateLimits) limits the outgoing network traffic of the job, in bytes.
- [SetUIRestrictions](cref:Meziantou.Framework.Win32.JobObject.SetUIRestrictions) prevents the processes from using the user-interface handles, such as the windows, of the processes outside the job ([Handles](cref:Meziantou.Framework.Win32.JobObjectUILimit.Handles)), reading or writing the clipboard, using the global atoms, changing the display settings or the system parameters, switching desktops, or logging off the user. Combine the [JobObjectUILimit](cref:Meziantou.Framework.Win32.JobObjectUILimit) flags.
- [SetSecurityLimits](cref:Meziantou.Framework.Win32.JobObject.SetSecurityLimits) is rejected by current versions of Windows, which no longer support security limits on a job: it throws a `Win32Exception` ("The request is not supported").

## Terminate the processes

[Terminate](cref:Meziantou.Framework.Win32.JobObject.Terminate) terminates all the processes of the job, and of the jobs nested in it. Their exit code is `1` unless you specify one:

<!-- ref:../../tests/Meziantou.Framework.Win32.Jobs.Tests/JobObjectTests.cs;region=JobObject_Terminate;format=md-fenced-code-block;dedent=true -->
```csharp
job.Terminate();
job.Terminate(exitCode: 1);
```
<!-- endref -->

## Read the usage of the job

<!-- ref:../../tests/Meziantou.Framework.Win32.Jobs.Tests/JobObjectTests.cs;region=JobObject_AccountingInformation;format=md-fenced-code-block;dedent=true -->
```csharp
var basicInfo = job.GetBasicAccountingInformation();
var basicAndIoInfo = job.GetBasicAndIoAccountingInformation();
var memoryInfo = job.GetMemoryAccountingInformation();
```
<!-- endref -->

- [GetBasicAccountingInformation](cref:Meziantou.Framework.Win32.JobObject.GetBasicAccountingInformation) returns the CPU time ([TotalUserTime](cref:Meziantou.Framework.Win32.JobObjectBasicAccountingInformation.TotalUserTime), [TotalKernelTime](cref:Meziantou.Framework.Win32.JobObjectBasicAccountingInformation.TotalKernelTime)), the page faults and the number of processes ([ActiveProcesses](cref:Meziantou.Framework.Win32.JobObjectBasicAccountingInformation.ActiveProcesses), [TotalProcesses](cref:Meziantou.Framework.Win32.JobObjectBasicAccountingInformation.TotalProcesses), [TotalTerminatedProcesses](cref:Meziantou.Framework.Win32.JobObjectBasicAccountingInformation.TotalTerminatedProcesses)).
- [GetBasicAndIoAccountingInformation](cref:Meziantou.Framework.Win32.JobObject.GetBasicAndIoAccountingInformation) adds the IO counters: the number of read, write and other operations, and the bytes they transferred.
- [GetMemoryAccountingInformation](cref:Meziantou.Framework.Win32.JobObject.GetMemoryAccountingInformation) returns the peak memory used by the job and by one of its processes ([PeakJobMemoryUsed](cref:Meziantou.Framework.Win32.JobObjectMemoryAccountingInformation.PeakJobMemoryUsed), [PeakProcessMemoryUsed](cref:Meziantou.Framework.Win32.JobObjectMemoryAccountingInformation.PeakProcessMemoryUsed)).

Windows can add helper processes, such as the console host of a console application, to the job: the counts include them.

## Share a job between processes

A job object can have a name. Another process opens it by its name with [JobObject.Open](cref:Meziantou.Framework.Win32.JobObject.Open), or [JobObject.TryOpen](cref:Meziantou.Framework.Win32.JobObject.TryOpen), which returns `false` when no job object has this name:

<!-- ref:../../tests/Meziantou.Framework.Win32.Jobs.Tests/JobObjectTests.cs;region=JobObject_NamedJob;format=md-fenced-code-block;dedent=true -->
```csharp
var name = "MyApplication-" + Guid.NewGuid().ToString("N");

// CreatedNew is false when a job object with this name already exists: the instance attaches to it
using var job = new JobObject(name);
Assert.True(job.CreatedNew);

// Another process can open the job object by its name
if (JobObject.TryOpen(JobObjectAccessRights.Query | JobObjectAccessRights.AssignProcess, inherited: false, name, out var existingJob))
{
    using (existingJob)
    {
        using var currentProcess = Process.GetCurrentProcess();
        Assert.False(existingJob.IsAssignedToProcess(currentProcess));
    }
}
```
<!-- endref -->

- The name cannot contain a null character: the constructor and the methods that open a job object throw an `ArgumentException`.
- When a job object with the name already exists, the constructor attaches to it instead of creating a new one: [CreatedNew](cref:Meziantou.Framework.Win32.JobObject.CreatedNew) is then `false`, and the instance shares the limits, the processes and the lifetime of the existing job. Use a unique name, or check [CreatedNew](cref:Meziantou.Framework.Win32.JobObject.CreatedNew), when the application needs a job of its own.
- [JobObjectAccessRights](cref:Meziantou.Framework.Win32.JobObjectAccessRights) sets what the opened instance can do: [Query](cref:Meziantou.Framework.Win32.JobObjectAccessRights.Query), [AssignProcess](cref:Meziantou.Framework.Win32.JobObjectAccessRights.AssignProcess), [Terminate](cref:Meziantou.Framework.Win32.JobObjectAccessRights.Terminate), [SetAttributes](cref:Meziantou.Framework.Win32.JobObjectAccessRights.SetAttributes) and so on. A call that needs a right the handle does not have throws a `Win32Exception`.
- [IsAssignedToProcess](cref:Meziantou.Framework.Win32.JobObject.IsAssignedToProcess) tells whether a process belongs to the job.

The methods throw a `Win32Exception` when Windows rejects the operation.
