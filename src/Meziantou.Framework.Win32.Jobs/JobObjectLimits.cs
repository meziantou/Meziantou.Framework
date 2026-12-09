using Windows.Win32.System.JobObjects;

namespace Meziantou.Framework.Win32;

/// <summary>Defines a job object limits.</summary>
/// <remarks>
/// A limit applies only when its property is set to a non-<see langword="null"/> value. Leave a property
/// <see langword="null"/> - the default - to leave that limit alone.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Win32.Jobs.Tests/JobObjectTests.cs" ref:region="JobObjectLimits_SetLimits" ref:dedent="true">
/// using var job = new JobObject();
/// var limits = new JobObjectLimits
/// {
///     Flags = JobObjectLimitFlags.KillOnJobClose,
///     ActiveProcessLimit = 10,
///     ProcessMemoryLimit = 100 * 1024 * 1024, // 100 MB
/// };
/// job.SetLimits(limits);
/// </code>
/// </example>
public sealed class JobObjectLimits
{
    // The flags that the properties set: Flags holds every other flag
    private const JOB_OBJECT_LIMIT PropertyLimitFlags =
        JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PROCESS_TIME |
        JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_JOB_TIME |
        JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_WORKINGSET |
        JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_ACTIVE_PROCESS |
        JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_AFFINITY |
        JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PRIORITY_CLASS |
        JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_SCHEDULING_CLASS |
        JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PROCESS_MEMORY |
        JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_JOB_MEMORY;

    // The job and the per-job time limit that GetLimits read. Setting the limit again adds the time already used to it,
    // so SetLimits keeps the limit of this job instead when PerJobUserTimeLimit still has this value.
    private JobObject? _perJobUserTimeLimitSource;
    private long _perJobUserTimeLimitReadValue;

    /// <summary>Defines options for a job object.</summary>
    /// <value>The options for a job object.</value>
    public JobObjectLimitFlags Flags { get; set; }

    /// <summary>Gets or sets the per-process user-mode execution time limit, in 100-nanosecond ticks.</summary>
    /// <value>The per-process user-mode execution time limit, in 100-nanosecond ticks, or <see langword="null"/> to apply no limit.</value>
    public long? PerProcessUserTimeLimit { get; set; }

    /// <summary>Gets or sets the per-job user-mode execution time limit, in 100-nanosecond ticks.</summary>
    /// <value>The per-job user-mode execution time limit, in 100-nanosecond ticks, or <see langword="null"/> to apply no limit.</value>
    /// <remarks>
    /// <para>
    /// Windows adds the user-mode time that the processes of the job have already used to this limit when
    /// <see cref="JobObject.SetLimits(JobObjectLimits)"/> sets it, and <see cref="JobObject.GetLimits"/> returns the sum.
    /// </para>
    /// <para>
    /// When the value is still the one that <see cref="JobObject.GetLimits"/> read from a job, <see cref="JobObject.SetLimits(JobObjectLimits)"/>
    /// on that same <see cref="JobObject"/> keeps the limit of the job as it is, instead of adding the time used again.
    /// </para>
    /// </remarks>
    public long? PerJobUserTimeLimit { get; set; }

    /// <summary>Gets or sets the minimum working set size for each process associated with the job.</summary>
    /// <value>The minimum working set size for each process associated with the job, or <see langword="null"/> to apply no limit.</value>
    /// <remarks>Windows applies the working set limit only when both <see cref="MinimumWorkingSetSize"/> and <see cref="MaximumWorkingSetSize"/> are set.</remarks>
    public nuint? MinimumWorkingSetSize { get; set; }

    /// <summary>Gets or sets the maximum working set size for each process associated with the job.</summary>
    /// <value>The maximum working set size for each process associated with the job, or <see langword="null"/> to apply no limit.</value>
    /// <remarks>Windows applies the working set limit only when both <see cref="MinimumWorkingSetSize"/> and <see cref="MaximumWorkingSetSize"/> are set.</remarks>
    public nuint? MaximumWorkingSetSize { get; set; }

    /// <summary>Gets or sets the active process limit for the job.</summary>
    /// <value>The active process limit for the job, or <see langword="null"/> to apply no limit. A value of <c>0</c> is an explicit limit of zero processes, which makes the job reject every process.</value>
    public uint? ActiveProcessLimit { get; set; }

    /// <summary>Gets or sets the processor affinity for all processes associated with the job.</summary>
    /// <value>The processor affinity for all processes associated with the job, or <see langword="null"/> to apply no limit.</value>
    public nuint? Affinity { get; set; }

    /// <summary>Gets or sets priority class for all processes associated with the job.</summary>
    /// <value>The priority class for all processes associated with the job, or <see langword="null"/> to apply no limit.</value>
    public uint? PriorityClass { get; set; }

    /// <summary>Gets or sets scheduling class for all processes associated with the job.</summary>
    /// <value>The scheduling class for all processes associated with the job, or <see langword="null"/> to apply no limit.</value>
    public uint? SchedulingClass { get; set; }

    /// <summary>Gets or sets the limit for the virtual memory that can be committed by a process.</summary>
    /// <value>The limit for the virtual memory that can be committed by a process, or <see langword="null"/> to apply no limit.</value>
    public nuint? ProcessMemoryLimit { get; set; }

    /// <summary>Gets or sets limit for the virtual memory that can be committed for the job.</summary>
    /// <value>The limit for the virtual memory that can be committed for the job, or <see langword="null"/> to apply no limit.</value>
    public nuint? JobMemoryLimit { get; set; }

    internal JOB_OBJECT_LIMIT ComputeLimitFlags(JobObject job)
    {
        var flags = (JOB_OBJECT_LIMIT)Flags;

        if (PerProcessUserTimeLimit.HasValue)
            flags |= JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PROCESS_TIME;

        if (PerJobUserTimeLimit.HasValue)
        {
            // Windows does not accept both flags
            if (ReferenceEquals(_perJobUserTimeLimitSource, job) && PerJobUserTimeLimit.Value == _perJobUserTimeLimitReadValue)
            {
                flags |= JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PRESERVE_JOB_TIME;
            }
            else
            {
                flags |= JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_JOB_TIME;
            }
        }

        if (MinimumWorkingSetSize.HasValue || MaximumWorkingSetSize.HasValue)
            flags |= JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_WORKINGSET;

        if (ActiveProcessLimit.HasValue)
            flags |= JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_ACTIVE_PROCESS;

        if (Affinity.HasValue)
            flags |= JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_AFFINITY;

        if (PriorityClass.HasValue)
            flags |= JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PRIORITY_CLASS;

        if (SchedulingClass.HasValue)
            flags |= JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_SCHEDULING_CLASS;

        if (ProcessMemoryLimit.HasValue)
            flags |= JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PROCESS_MEMORY;

        if (JobMemoryLimit.HasValue)
            flags |= JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_JOB_MEMORY;

        return flags;
    }

    internal static JobObjectLimits FromNative(in JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, JobObject source)
    {
        var basicLimits = info.BasicLimitInformation;
        var flags = basicLimits.LimitFlags;
        var hasWorkingSetLimit = flags.HasFlag(JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_WORKINGSET);
        var hasPerJobUserTimeLimit = flags.HasFlag(JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_JOB_TIME);

        return new JobObjectLimits
        {
            _perJobUserTimeLimitSource = hasPerJobUserTimeLimit ? source : null,
            _perJobUserTimeLimitReadValue = basicLimits.PerJobUserTimeLimit,
            Flags = (JobObjectLimitFlags)(flags & ~(PropertyLimitFlags | JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PRESERVE_JOB_TIME)),
            PerProcessUserTimeLimit = flags.HasFlag(JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PROCESS_TIME) ? basicLimits.PerProcessUserTimeLimit : null,
            PerJobUserTimeLimit = hasPerJobUserTimeLimit ? basicLimits.PerJobUserTimeLimit : null,
            MinimumWorkingSetSize = hasWorkingSetLimit ? basicLimits.MinimumWorkingSetSize : null,
            MaximumWorkingSetSize = hasWorkingSetLimit ? basicLimits.MaximumWorkingSetSize : null,
            ActiveProcessLimit = flags.HasFlag(JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_ACTIVE_PROCESS) ? basicLimits.ActiveProcessLimit : null,
            Affinity = flags.HasFlag(JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_AFFINITY) ? basicLimits.Affinity : null,
            PriorityClass = flags.HasFlag(JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PRIORITY_CLASS) ? basicLimits.PriorityClass : null,
            SchedulingClass = flags.HasFlag(JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_SCHEDULING_CLASS) ? basicLimits.SchedulingClass : null,
            ProcessMemoryLimit = flags.HasFlag(JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_PROCESS_MEMORY) ? info.ProcessMemoryLimit : null,
            JobMemoryLimit = flags.HasFlag(JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_JOB_MEMORY) ? info.JobMemoryLimit : null,
        };
    }
}
