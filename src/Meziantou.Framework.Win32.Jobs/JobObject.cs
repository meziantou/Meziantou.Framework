using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Windows.Win32.Foundation;
using Windows.Win32.System.JobObjects;

namespace Meziantou.Framework.Win32;

/// <summary>A utility class that represents a Windows job object. Job objects allow groups of processes to be managed as a unit.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Win32.Jobs.Tests/JobObjectTests.cs" ref:region="JobObject_KillOnJobClose" ref:dedent="true">
/// using var job = new JobObject();
/// job.SetLimits(new JobObjectLimits
/// {
///     Flags = JobObjectLimitFlags.KillOnJobClose,
/// });
///
/// // Start a child process and assign it to the job
/// using var childProcess = Process.Start(new ProcessStartInfo("ping", "127.0.0.1 -n 100") { CreateNoWindow = true })!;
/// job.AssignProcess(childProcess);
///
/// // Disposing the job terminates the child process
/// job.Dispose();
/// childProcess.WaitForExit();
/// </code>
/// </example>
[SupportedOSPlatform("windows5.1.2600")]
public sealed class JobObject : IDisposable
{
    // CPU rates are expressed as a percentage times 100, so 10,000 is 100%.
    private const int MaxCpuRate = 10_000;
    private const int MinCpuWeight = 1;
    private const int MaxCpuWeight = 9;

    private readonly SafeFileHandle _jobHandle;

    private JobObject(SafeFileHandle jobHandle)
    {
        _jobHandle = jobHandle;
        CreatedNew = false;
    }

    /// <summary>
    /// Gets a value indicating whether this instance created the underlying job object.
    /// </summary>
    /// <value>
    /// <see langword="true"/> when the constructor created a new job object;
    /// <see langword="false"/> when a job object with the requested name already existed and this
    /// instance attached to it, or when the instance was returned by <see cref="Open"/> or <see cref="TryOpen"/>.
    /// </value>
    /// <remarks>
    /// Job objects share a namespace with events, semaphores, mutexes, waitable timers and file-mapping
    /// objects, and <c>CreateJobObject</c> returns a handle to the existing object rather than failing when
    /// the name is taken. Check this property when the caller needs an isolated job: attaching to a job
    /// created elsewhere means inheriting its limits, its process set and its lifetime.
    /// </remarks>
    public bool CreatedNew { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="JobObject"/> class. The associated job object will have no name.
    /// </summary>
    public JobObject()
        : this(name: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="JobObject"/> class.
    /// </summary>
    /// <param name="name">The job object name. May be null.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> contains a null character.</exception>
    public JobObject(string? name)
        : this(name, inheritHandle: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="JobObject"/> class.
    /// </summary>
    /// <param name="name">The job object name. May be null.</param>
    /// <param name="inheritHandle">A Boolean value that specifies whether the returned handle is inherited when a new process is created. If this member is <see langword="true" />, the new process inherits the handle.</param>
    /// <remarks>
    /// When <paramref name="name"/> matches a job object that already exists, this attaches to that job
    /// object instead of creating a new one. Inspect <see cref="CreatedNew"/> to tell the two apart.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="name"/> contains a null character.</exception>
    public JobObject(string? name, bool inheritHandle)
    {
        ThrowIfInvalidName(name);
        unsafe
        {
            var atts = new Windows.Win32.Security.SECURITY_ATTRIBUTES
            {
                bInheritHandle = inheritHandle,
                lpSecurityDescriptor = IntPtr.Zero.ToPointer(),
                nLength = (uint)sizeof(Windows.Win32.Security.SECURITY_ATTRIBUTES),
            };

            _jobHandle = Windows.Win32.PInvoke.CreateJobObject(atts, name);
            var lastError = Marshal.GetLastWin32Error();
            if (_jobHandle.IsInvalid)
            {
                _jobHandle.Dispose();
                throw new Win32Exception(lastError);
            }

            CreatedNew = lastError != (int)WIN32_ERROR.ERROR_ALREADY_EXISTS;
        }
    }

    /// <summary>Opens an existing job object.</summary>
    /// <param name="desiredAccess">The access rights for the job object.</param>
    /// <param name="inherited">If this value is true, processes created by this process will inherit the handle. Otherwise, the processes do not inherit this handle.</param>
    /// <param name="name">The name of the job object to be opened.</param>
    /// <returns>A <see cref="JobObject"/> instance representing the opened job object.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> contains a null character.</exception>
    /// <exception cref="Win32Exception">The job object could not be opened.</exception>
    public static JobObject Open(JobObjectAccessRights desiredAccess, bool inherited, string name)
    {
        ThrowIfInvalidName(name);

        var handle = Windows.Win32.PInvoke.OpenJobObject((uint)desiredAccess, inherited, name);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            var lastError = Marshal.GetLastWin32Error();
            throw new Win32Exception(lastError);
        }

        return new JobObject(handle);
    }

    /// <summary>Attempts to open an existing job object.</summary>
    /// <param name="desiredAccess">The access rights for the job object.</param>
    /// <param name="inherited">If this value is true, processes created by this process will inherit the handle. Otherwise, the processes do not inherit this handle.</param>
    /// <param name="name">The name of the job object to be opened.</param>
    /// <param name="jobObject">When this method returns, contains the opened job object if the operation succeeded, or null if the job object was not found.</param>
    /// <returns><see langword="true"/> if the job object was successfully opened; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> contains a null character.</exception>
    /// <exception cref="Win32Exception">An error occurred while attempting to open the job object (other than the job object not being found).</exception>
    public static bool TryOpen(JobObjectAccessRights desiredAccess, bool inherited, string name, [NotNullWhen(true)] out JobObject? jobObject)
    {
        ThrowIfInvalidName(name);

        var handle = Windows.Win32.PInvoke.OpenJobObject((uint)desiredAccess, inherited, name);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            var lastError = Marshal.GetLastWin32Error();
            if (lastError == (int)Windows.Win32.Foundation.WIN32_ERROR.ERROR_FILE_NOT_FOUND)
            {
                jobObject = null;
                return false;
            }

            throw new Win32Exception(lastError);
        }

        jobObject = new JobObject(handle);
        return true;
    }

    // Windows reads the name up to its first null character, which can be the name of another job object
    private static void ThrowIfInvalidName(string? name)
    {
        if (name is not null && name.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("The name contains a null character", nameof(name));
    }

    public void Dispose() => _jobHandle.Dispose();

    /// <summary>Terminates all processes currently associated with the job. If the job is nested, this function terminates all processes currently associated with the job and all of its child jobs in the hierarchy.</summary>
    /// <exception cref="Win32Exception">The processes could not be terminated.</exception>
    public void Terminate()
    {
        Terminate(1);
    }

    /// <summary>Terminates all processes currently associated with the job. If the job is nested, this function terminates all processes currently associated with the job and all of its child jobs in the hierarchy.</summary>
    /// <param name="exitCode">The exit code to be used by all processes and threads in the job object.</param>
    /// <exception cref="Win32Exception">The processes could not be terminated. This happens when the handle does not have the <see cref="JobObjectAccessRights.Terminate"/> access right.</exception>
    public void Terminate(int exitCode)
    {
        if (!Windows.Win32.PInvoke.TerminateJobObject(_jobHandle, unchecked((uint)exitCode)))
        {
            var err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err);
        }
    }

    /// <summary>Assigns a process to an existing job object.</summary>
    /// <param name="process">The process.</param>
    public void AssignProcess(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        // The SafeHandle overload keeps the process handle alive (DangerousAddRef/DangerousRelease) during the native call,
        // so it cannot be closed by the finalizer of an unreferenced Process and reused by another process.
        if (!Windows.Win32.PInvoke.AssignProcessToJobObject(_jobHandle, process.SafeHandle))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    /// <summary>Assigns a process to an existing job object.</summary>
    /// <param name="processHandle">The process handle.</param>
    /// <remarks>The caller must keep <paramref name="processHandle"/> open for the duration of the call. Prefer <see cref="AssignProcess(Process)"/> when a <see cref="Process"/> instance is available.</remarks>
    public void AssignProcess(IntPtr processHandle)
    {
        unsafe
        {
            var addedRef = false;
            try
            {
                _jobHandle.DangerousAddRef(ref addedRef);
                if (!Windows.Win32.PInvoke.AssignProcessToJobObject((HANDLE)_jobHandle.DangerousGetHandle(), (HANDLE)processHandle))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
            }
            finally
            {
                if (addedRef)
                {
                    _jobHandle.DangerousRelease();
                }
            }
        }
    }

    /// <summary>Sets limits to the job.</summary>
    /// <param name="limits">The limits. May not be null.</param>
    public void SetLimits(JobObjectLimits limits)
    {
        unsafe
        {
            ArgumentNullException.ThrowIfNull(limits);

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    ActiveProcessLimit = limits.ActiveProcessLimit.GetValueOrDefault(),
                    Affinity = limits.Affinity.GetValueOrDefault(),
                    MaximumWorkingSetSize = limits.MaximumWorkingSetSize.GetValueOrDefault(),
                    MinimumWorkingSetSize = limits.MinimumWorkingSetSize.GetValueOrDefault(),
                    PerJobUserTimeLimit = limits.PerJobUserTimeLimit.GetValueOrDefault(),
                    PerProcessUserTimeLimit = limits.PerProcessUserTimeLimit.GetValueOrDefault(),
                    PriorityClass = limits.PriorityClass.GetValueOrDefault(),
                    SchedulingClass = limits.SchedulingClass.GetValueOrDefault(),
                    LimitFlags = limits.ComputeLimitFlags(this),
                },
                ProcessMemoryLimit = limits.ProcessMemoryLimit.GetValueOrDefault(),
                JobMemoryLimit = limits.JobMemoryLimit.GetValueOrDefault(),
            };

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.SetInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation, &info, (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }
        }
    }

    /// <summary>Gets the limits of the job.</summary>
    /// <returns>
    /// The limits of the job. A limit that is not set is <see langword="null"/>, so passing the result to
    /// <see cref="SetLimits(JobObjectLimits)"/> of this instance sets the same limits, the per-job time limit included
    /// (see <see cref="JobObjectLimits.PerJobUserTimeLimit"/>).
    /// </returns>
    /// <exception cref="Win32Exception">The limits could not be read. This happens when the handle does not have the <see cref="JobObjectAccessRights.Query"/> access right.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Win32.Jobs.Tests/JobObjectTests.cs" ref:region="JobObject_AddLimit" ref:dedent="true">
    /// using var job = new JobObject();
    /// job.SetLimits(new JobObjectLimits
    /// {
    ///     Flags = JobObjectLimitFlags.KillOnJobClose,
    /// });
    ///
    /// // SetLimits replaces every limit: read the current limits to add one to them
    /// var limits = job.GetLimits();
    /// limits.ActiveProcessLimit = 4;
    /// job.SetLimits(limits);
    ///
    /// limits = job.GetLimits();
    /// Assert.Equal(JobObjectLimitFlags.KillOnJobClose, limits.Flags);
    /// Assert.Equal(4u, limits.ActiveProcessLimit);
    /// </code>
    /// </example>
    public JobObjectLimits GetLimits()
    {
        unsafe
        {
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.QueryInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation, &info, (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION), null))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }

            return JobObjectLimits.FromNative(in info, this);
        }
    }

    /// <summary>Sets UI restrictions for processes in the job.</summary>
    /// <param name="limits">The UI restrictions to apply to the job.</param>
    /// <exception cref="Win32Exception">The UI restrictions could not be set.</exception>
    public void SetUIRestrictions(JobObjectUILimit limits)
    {
        unsafe
        {
            var restriction = new JOBOBJECT_BASIC_UI_RESTRICTIONS
            {
                UIRestrictionsClass = (JOB_OBJECT_UILIMIT)limits,
            };

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.SetInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectBasicUIRestrictions, &restriction, (uint)sizeof(JOBOBJECT_BASIC_UI_RESTRICTIONS)))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }
        }
    }

    /// <summary>
    /// Set the job's CPU rate is a hard limit. After the job reaches its CPU
    /// cycle limit for the current scheduling interval, no threads associated
    /// with the job will run until the next interval.
    /// </summary>
    /// <param name="cpuRate">
    /// Specifies the portion of processor cycles that the threads in a job object
    /// can use during each scheduling interval, as the number of cycles per 10,000 cycles.
    /// For example, to let the job use 20% of the CPU, set CpuRate to 20 times 100, or 2,000.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cpuRate"/> is not between 1 and 10,000.</exception>
    public void SetCpuRateHardCap(int cpuRate)
    {
        unsafe
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(cpuRate, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(cpuRate, MaxCpuRate);

            var restriction = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
            {
                ControlFlags = JOB_OBJECT_CPU_RATE_CONTROL.JOB_OBJECT_CPU_RATE_CONTROL_ENABLE | JOB_OBJECT_CPU_RATE_CONTROL.JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP,
                Anonymous = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION._Anonymous_e__Union
                {
                    CpuRate = (uint)cpuRate,
                },
            };

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.SetInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectCpuRateControlInformation, &restriction, (uint)sizeof(JOBOBJECT_CPU_RATE_CONTROL_INFORMATION)))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }
        }
    }

    /// <summary>Get the job's CPU rate control policy and the values that belong to it.</summary>
    /// <returns>
    /// A <see cref="JobObjectCpuHardCap"/> describing the active policy. Windows stores the rate, the
    /// weight and the min/max pair in a union, so only the members matching
    /// <see cref="JobObjectCpuHardCap.Mode"/> carry a meaningful value.
    /// </returns>
    /// <exception cref="Win32Exception">The operation failed.</exception>
    public JobObjectCpuHardCap GetCpuRateHardCap()
    {
        unsafe
        {
            var restriction = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION();

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.QueryInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectCpuRateControlInformation, &restriction, (uint)sizeof(JOBOBJECT_CPU_RATE_CONTROL_INFORMATION), null))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }

            var mode = restriction.ControlFlags switch
            {
                var flags when !flags.HasFlag(JOB_OBJECT_CPU_RATE_CONTROL.JOB_OBJECT_CPU_RATE_CONTROL_ENABLE) => JobObjectCpuRateControlMode.Disabled,
                var flags when flags.HasFlag(JOB_OBJECT_CPU_RATE_CONTROL.JOB_OBJECT_CPU_RATE_CONTROL_WEIGHT_BASED) => JobObjectCpuRateControlMode.Weight,
                var flags when flags.HasFlag(JOB_OBJECT_CPU_RATE_CONTROL.JOB_OBJECT_CPU_RATE_CONTROL_MIN_MAX_RATE) => JobObjectCpuRateControlMode.MinMaxRate,
                _ => JobObjectCpuRateControlMode.HardCap,
            };

            return mode switch
            {
                JobObjectCpuRateControlMode.Weight => new JobObjectCpuHardCap
                {
                    Enabled = true,
                    Mode = mode,
                    Weight = (int)restriction.Anonymous.Weight,
                },
                JobObjectCpuRateControlMode.MinMaxRate => new JobObjectCpuHardCap
                {
                    Enabled = true,
                    Mode = mode,
                    MinRate = restriction.Anonymous.Anonymous.MinRate,
                    MaxRate = restriction.Anonymous.Anonymous.MaxRate,
                },
                JobObjectCpuRateControlMode.HardCap => new JobObjectCpuHardCap
                {
                    Enabled = true,
                    Mode = mode,
                    Rate = (int)restriction.Anonymous.CpuRate,
                },
                _ => new JobObjectCpuHardCap
                {
                    Enabled = false,
                    Mode = JobObjectCpuRateControlMode.Disabled,
                },
            };
        }
    }

    /// <summary>Disables the job's CPU rate limit.</summary>
    public void DisableCpuRateHardCap()
    {
        unsafe
        {
            var restriction = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION();

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.SetInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectCpuRateControlInformation, &restriction, (uint)sizeof(JOBOBJECT_CPU_RATE_CONTROL_INFORMATION)))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }
        }
    }

    /// <summary>Set the job's CPU rate is calculated based on its relative weight to the weight of other jobs.</summary>
    /// <param name="weight">
    /// Specifies the scheduling weight of the job object, which determines the share of processor time given to the job relative to other workloads on the processor.
    /// This member can be a value from 1 through 9, where 1 is the smallest share and 9 is the largest share.The default is 5, which should be used for most workloads.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="weight"/> is not between 1 and 9.</exception>
    public void SetCpuRateWeight(int weight)
    {
        unsafe
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(weight, MinCpuWeight);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(weight, MaxCpuWeight);

            var restriction = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
            {
                ControlFlags = JOB_OBJECT_CPU_RATE_CONTROL.JOB_OBJECT_CPU_RATE_CONTROL_ENABLE | JOB_OBJECT_CPU_RATE_CONTROL.JOB_OBJECT_CPU_RATE_CONTROL_WEIGHT_BASED,
                Anonymous = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION._Anonymous_e__Union
                {
                    Weight = (uint)weight,
                },
            };

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.SetInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectCpuRateControlInformation, &restriction, (uint)sizeof(JOBOBJECT_CPU_RATE_CONTROL_INFORMATION)))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }
        }
    }

    /// <summary>Set the job's CPU rate is a hard limit. After the job reaches its CPU cycle limit for the current scheduling interval, no threads associated with the job will run until the next interval.</summary>
    /// <param name="minRate">
    /// Specifies the minimum portion of the processor cycles that the threads in a job object can reserve during each scheduling interval.
    /// Specify this rate as a percentage times 100. For example, to set a minimum rate of 50%, specify 50 times 100, or 5,000.
    /// </param>
    /// <param name="maxRate">
    /// Specifies the maximum portion of processor cycles that the threads in a job object can use during each scheduling interval.
    /// Specify this rate as a percentage times 100. For example, to set a maximum rate of 50%, specify 50 times 100, or 5,000.
    ///
    /// After the job reaches this limit for a scheduling interval, no threads associated with the job can run until the next scheduling interval.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minRate"/> or <paramref name="maxRate"/> is not between 1 and 10,000, or <paramref name="minRate"/> is greater than <paramref name="maxRate"/>.</exception>
    public void SetCpuRate(int minRate, int maxRate)
    {
        unsafe
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(minRate, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(minRate, MaxCpuRate);
            ArgumentOutOfRangeException.ThrowIfLessThan(maxRate, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(maxRate, MaxCpuRate);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(minRate, maxRate);

            var restriction = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
            {
                ControlFlags = JOB_OBJECT_CPU_RATE_CONTROL.JOB_OBJECT_CPU_RATE_CONTROL_ENABLE | JOB_OBJECT_CPU_RATE_CONTROL.JOB_OBJECT_CPU_RATE_CONTROL_MIN_MAX_RATE,
                Anonymous = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION._Anonymous_e__Union
                {
                    Anonymous = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION._Anonymous_e__Union._Anonymous_e__Struct
                    {
                        MinRate = (ushort)minRate,
                        MaxRate = (ushort)maxRate,
                    },
                },
            };

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.SetInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectCpuRateControlInformation, &restriction, (uint)sizeof(JOBOBJECT_CPU_RATE_CONTROL_INFORMATION)))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }
        }
    }

    /// <summary>Set bandwidth limits for the job.</summary>
    /// <param name="maxBandwidth">The maximum bandwidth for outgoing network traffic for the job, in bytes.</param>
    public void SetNetRateLimits(ulong maxBandwidth)
    {
        unsafe
        {
            var restriction = new JOBOBJECT_NET_RATE_CONTROL_INFORMATION
            {
                ControlFlags = JOB_OBJECT_NET_RATE_CONTROL_FLAGS.JOB_OBJECT_NET_RATE_CONTROL_ENABLE | JOB_OBJECT_NET_RATE_CONTROL_FLAGS.JOB_OBJECT_NET_RATE_CONTROL_MAX_BANDWIDTH,
                MaxBandwidth = maxBandwidth,
            };

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.SetInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectNetRateControlInformation, &restriction, (uint)sizeof(JOBOBJECT_NET_RATE_CONTROL_INFORMATION)))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }
        }
    }

    /// <summary>Set security limits for the job.</summary>
    public void SetSecurityLimits(JobObjectSecurityLimit securityLimit)
    {
        unsafe
        {
            var restriction = new JOBOBJECT_SECURITY_LIMIT_INFORMATION
            {
                SecurityLimitFlags = (JOB_OBJECT_SECURITY)securityLimit,
            };

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.SetInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectSecurityLimitInformation, &restriction, (uint)sizeof(JOBOBJECT_SECURITY_LIMIT_INFORMATION)))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }
        }
    }

    /// <summary>Sets I/O limits on a job object.</summary>
    [SupportedOSPlatform("windows10.0.10240")]
    public void SetIoLimits(JobIoRateLimits limits)
    {
        fixed (char* volumeNamePtr = limits.VolumeName)
        {
            var restriction = new JOBOBJECT_IO_RATE_CONTROL_INFORMATION
            {
                ControlFlags = (JOB_OBJECT_IO_RATE_CONTROL_FLAGS)limits.ControlFlags,
                BaseIoSize = limits.BaseIoSize,
                MaxBandwidth = limits.MaxBandwidth,
                MaxIops = limits.MaxIops,
                ReservationIops = limits.ReservationIops,
                VolumeName = volumeNamePtr,
            };

            if (Windows.Win32.PInvoke.SetIoRateControlInformationJobObject(_jobHandle, in restriction) == 0)
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }
        }
    }

    /// <summary>Get the job's basic accounting information.</summary>
    /// <returns><see cref="JobObjectBasicAccountingInformation"/> record containing basic accounting information.</returns>
    /// <exception cref="Win32Exception">The operation failed.</exception>
    public JobObjectBasicAccountingInformation GetBasicAccountingInformation()
    {
        unsafe
        {
            var info = new JOBOBJECT_BASIC_ACCOUNTING_INFORMATION();

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.QueryInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectBasicAccountingInformation, &info, (uint)sizeof(JOBOBJECT_BASIC_ACCOUNTING_INFORMATION), null))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }

            return new JobObjectBasicAccountingInformation
            {
                TotalUserTime = new(info.TotalUserTime),
                TotalKernelTime = new(info.TotalKernelTime),
                ThisPeriodTotalUserTime = new(info.ThisPeriodTotalUserTime),
                ThisPeriodTotalKernelTime = new(info.ThisPeriodTotalKernelTime),
                TotalPageFaultCount = info.TotalPageFaultCount,
                TotalProcesses = info.TotalProcesses,
                ActiveProcesses = info.ActiveProcesses,
                TotalTerminatedProcesses = info.TotalTerminatedProcesses,
            };
        }
    }

    /// <summary>Get the job's basic and IO accounting information.</summary>
    /// <returns><see cref="JobObjectBasicAndIoAccountingInformation"/> record containing both basic and IO accounting information.</returns>
    /// <exception cref="Win32Exception">The operation failed.</exception>
    public JobObjectBasicAndIoAccountingInformation GetBasicAndIoAccountingInformation()
    {
        unsafe
        {
            var info = new JOBOBJECT_BASIC_AND_IO_ACCOUNTING_INFORMATION();

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.QueryInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectBasicAndIoAccountingInformation, &info, (uint)sizeof(JOBOBJECT_BASIC_AND_IO_ACCOUNTING_INFORMATION), null))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }

            return new JobObjectBasicAndIoAccountingInformation
            {
                BasicInfo = new JobObjectBasicAccountingInformation
                {
                    TotalUserTime = new(info.BasicInfo.TotalUserTime),
                    TotalKernelTime = new(info.BasicInfo.TotalKernelTime),
                    ThisPeriodTotalUserTime = new(info.BasicInfo.ThisPeriodTotalUserTime),
                    ThisPeriodTotalKernelTime = new(info.BasicInfo.ThisPeriodTotalKernelTime),
                    TotalPageFaultCount = info.BasicInfo.TotalPageFaultCount,
                    TotalProcesses = info.BasicInfo.TotalProcesses,
                    ActiveProcesses = info.BasicInfo.ActiveProcesses,
                    TotalTerminatedProcesses = info.BasicInfo.TotalTerminatedProcesses,
                },
                IoInfo = new JobObjectIoCounters
                {
                    ReadOperationCount = info.IoInfo.ReadOperationCount,
                    WriteOperationCount = info.IoInfo.WriteOperationCount,
                    OtherOperationCount = info.IoInfo.OtherOperationCount,
                    ReadTransferCount = info.IoInfo.ReadTransferCount,
                    WriteTransferCount = info.IoInfo.WriteTransferCount,
                    OtherTransferCount = info.IoInfo.OtherTransferCount,
                },
            };
        }
    }

    /// <summary>Get the job's memory accounting information.</summary>
    /// <returns><see cref="JobObjectMemoryAccountingInformation"/> record containing memory accounting information.</returns>
    /// <exception cref="Win32Exception">The operation failed.</exception>
    public JobObjectMemoryAccountingInformation GetMemoryAccountingInformation()
    {
        unsafe
        {
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();

            using var handleScope = new SafeHandleValue(_jobHandle);
            if (!Windows.Win32.PInvoke.QueryInformationJobObject((HANDLE)handleScope.Value, JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation, &info, (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION), null))
            {
                var err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err);
            }

            return new JobObjectMemoryAccountingInformation
            {
                PeakProcessMemoryUsed = info.PeakProcessMemoryUsed,
                PeakJobMemoryUsed = info.PeakJobMemoryUsed,
            };
        }
    }

    /// <summary>Determines whether the specified process is assigned to this job object.</summary>
    /// <param name="process">The process to check.</param>
    /// <returns><see langword="true"/> if the process is assigned to the job object; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="process"/> is <see langword="null"/>.</exception>
    /// <exception cref="Win32Exception">The operation failed.</exception>
    public bool IsAssignedToProcess(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        // The SafeHandle overload keeps both handles alive (DangerousAddRef/DangerousRelease) during the native call.
        if (Windows.Win32.PInvoke.IsProcessInJob(process.SafeHandle, _jobHandle, out var result))
            return result;

        var err = Marshal.GetLastWin32Error();
        throw new Win32Exception(err);
    }
}
