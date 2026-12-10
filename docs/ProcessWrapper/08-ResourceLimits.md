---
title: Resource limits
description: Limit the CPU, the memory and the number of processes of a command, with Windows Job Objects or Linux control groups.
---

## Limit CPU, memory and processes

<!-- ref:../../samples/Meziantou.Framework.ProcessWrapper.Samples/ReadmeExamples.cs;region=ProcessWrapper_ResourceLimits;format=md-fenced-code-block;dedent=true -->
```csharp
var result = await ProcessWrapper.Create("my-app")
    .WithLimits(new ProcessLimits
    {
        CpuPercentage = 50,            // 50% max CPU
        MemoryLimitInBytes = 512L * 1024 * 1024, // 512 MB
        ProcessCountLimit = 20,
    })
    .ExecuteAsync();
```
<!-- endref -->

| [ProcessLimits](cref:Meziantou.Framework.ProcessLimits) property | Limit |
| --- | --- |
| [CpuPercentage](cref:Meziantou.Framework.ProcessLimits.CpuPercentage) | The maximum CPU usage, between 1 and 100 |
| [MemoryLimitInBytes](cref:Meziantou.Framework.ProcessLimits.MemoryLimitInBytes) | The maximum memory usage, in bytes |
| [ProcessCountLimit](cref:Meziantou.Framework.ProcessLimits.ProcessCountLimit) | The maximum number of processes in the group: the process and its descendants |

`WithLimits(ProcessLimits)` replaces the limits, and `WithLimits(Action<ProcessLimits>)` changes the current ones.

The limits are applied with a Job Object on Windows and with a cgroup v2 control group on Linux. Other operating
systems, macOS included, throw a `PlatformNotSupportedException` when a limit is set. An out-of-range value throws an
`ArgumentOutOfRangeException` when the process starts.

The limits are applied once the process is started. On Windows with .NET 11, the process is started suspended and
resumed once the limits are applied, so it never runs without them.

## Windows Job Objects

[WithWindowsJobObject](cref:Meziantou.Framework.ProcessWrapper.WithWindowsJobObject) gives access to the [JobObject](cref:Meziantou.Framework.Win32.JobObject) (in the [Meziantou.Framework.Win32](cref:Meziantou.Framework.Win32.Jobs!N:Meziantou.Framework.Win32) namespace) for the settings that
[ProcessLimits](cref:Meziantou.Framework.ProcessLimits) does not cover:

<!-- ref:../../samples/Meziantou.Framework.ProcessWrapper.Samples/ReadmeExamples.cs;region=ProcessWrapper_WindowsJobObject;format=md-fenced-code-block;dedent=true -->
```csharp
var result = await ProcessWrapper.Create("my-app")
    .WithLimits(limits => limits.MemoryLimitInBytes = 512L * 1024 * 1024)
    .WithWindowsJobObject(job =>
    {
        job.SetLimits(new JobObjectLimits
        {
            Flags = JobObjectLimitFlags.KillOnJobClose,
        });
    })
    .ExecuteAsync();
```
<!-- endref -->

The callback runs before the limits of [ProcessLimits](cref:Meziantou.Framework.ProcessLimits) are added to the job. They are added to the limits
that the callback sets, even when it calls [SetLimits](cref:Meziantou.Framework.Win32.JobObject.SetLimits), which replaces all the limits of the job: this process
runs with the memory limit and [KillOnJobClose](cref:Meziantou.Framework.Win32.JobObjectLimitFlags.KillOnJobClose).

When the callback sets a limit that [ProcessLimits](cref:Meziantou.Framework.ProcessLimits) also sets, the value of the callback is kept, as on Linux:

| [ProcessLimits](cref:Meziantou.Framework.ProcessLimits) property | Job object limit that takes precedence |
| --- | --- |
| [CpuPercentage](cref:Meziantou.Framework.ProcessLimits.CpuPercentage) | The CPU rate that [SetCpuRateHardCap](cref:Meziantou.Framework.Win32.JobObject.SetCpuRateHardCap), [SetCpuRate](cref:Meziantou.Framework.Win32.JobObject.SetCpuRate), [SetCpuRateWeight](cref:Meziantou.Framework.Win32.JobObject.SetCpuRateWeight) or [DisableCpuRateHardCap](cref:Meziantou.Framework.Win32.JobObject.DisableCpuRateHardCap) set |
| [MemoryLimitInBytes](cref:Meziantou.Framework.ProcessLimits.MemoryLimitInBytes) | [JobMemoryLimit](cref:Meziantou.Framework.Win32.JobObjectLimits.JobMemoryLimit) |
| [ProcessCountLimit](cref:Meziantou.Framework.ProcessLimits.ProcessCountLimit) | [ActiveProcessLimit](cref:Meziantou.Framework.Win32.JobObjectLimits.ActiveProcessLimit) |

The other limits of [JobObjectLimits](cref:Meziantou.Framework.Win32.JobObjectLimits), such as [ProcessMemoryLimit](cref:Meziantou.Framework.Win32.JobObjectLimits.ProcessMemoryLimit), apply in addition to
[ProcessLimits](cref:Meziantou.Framework.ProcessLimits).

The callback runs on Windows only. Using [WithWindowsJobObject](cref:Meziantou.Framework.ProcessWrapper.WithWindowsJobObject) on another operating system throws a
`PlatformNotSupportedException` when the process starts.

## Linux control groups

[WithLinuxControlGroup](cref:Meziantou.Framework.ProcessWrapper.WithLinuxControlGroup) gives access to the [CGroup2](cref:Meziantou.Framework.Unix.ControlGroups.CGroup2) (in the [Meziantou.Framework.Unix.ControlGroups](cref:Meziantou.Framework.Unix.ControlGroups) namespace):

<!-- ref:../../samples/Meziantou.Framework.ProcessWrapper.Samples/ReadmeExamples.cs;region=ProcessWrapper_LinuxControlGroup;format=md-fenced-code-block;dedent=true -->
```csharp
var result = await ProcessWrapper.Create("my-app")
    .WithLinuxControlGroup(cgroup =>
    {
        cgroup.SetMemoryHigh(256L * 1024 * 1024);
    })
    .ExecuteAsync();
```
<!-- endref -->

The callback runs on Linux only. Using [WithLinuxControlGroup](cref:Meziantou.Framework.ProcessWrapper.WithLinuxControlGroup) on another operating system throws a
`PlatformNotSupportedException` when the process starts.
