namespace Meziantou.Framework.OpenTelemetryCollector;

public sealed class OpenTelemetryTailSampler : OpenTelemetrySampler
{
    // The interval used by the background sweep when it is not set: MaxTraceDuration can be longer than the periods a timer supports
    private static readonly TimeSpan MaxDefaultSweepInterval = TimeSpan.FromHours(1);

    // The periods supported by PeriodicTimer
    private static readonly TimeSpan MinSweepInterval = TimeSpan.FromMilliseconds(1);
    private static readonly TimeSpan MaxSweepInterval = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private TimeSpan _maxTraceDuration = TimeSpan.FromMinutes(2);
    private TimeSpan _decisionDelay = TimeSpan.Zero;
    private int _maxBufferedSpansPerTrace = 5000;
    private int _maxBufferedSpans = 100_000;
    private long _maxBufferedBytes = 256 * 1024 * 1024;
    private OpenTelemetryTailBufferOverflowPolicy _overflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace;
    private TimeSpan? _sweepInterval;

    /// <summary>Gets or sets how long a trace is buffered while waiting for its root span.</summary>
    /// <remarks>
    /// The decision about a trace is remembered for the same duration after its last span: the spans received after the
    /// evaluation of the trace follow the decision, without another call to <see cref="ShouldSample"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or zero.</exception>
    public TimeSpan MaxTraceDuration
    {
        get => _maxTraceDuration;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            _maxTraceDuration = value;
        }
    }

    /// <summary>Gets or sets how long the sampler waits after the root span before it evaluates the trace. The default is <see cref="TimeSpan.Zero"/>: the trace is evaluated as soon as its root span is received.</summary>
    /// <remarks>
    /// Each service exports its own spans, so the root span is often received before the spans of the other services. A delay
    /// lets <see cref="ShouldSample"/> see these spans, and groups them in the same request. A trace is never buffered longer
    /// than <see cref="MaxTraceDuration"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan DecisionDelay
    {
        get => _decisionDelay;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            _decisionDelay = value;
        }
    }

    /// <summary>Gets or sets how many spans a single trace can buffer before <see cref="OverflowPolicy"/> is applied to it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or zero.</exception>
    public int MaxBufferedSpansPerTrace
    {
        get => _maxBufferedSpansPerTrace;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxBufferedSpansPerTrace = value;
        }
    }

    /// <summary>Gets or sets how many spans can be buffered across all traces.</summary>
    /// <remarks>
    /// Exceeding this limit evicts whole buffered traces, largest first, until the buffer is at 90% of the limit, so that
    /// new traces keep being accepted and a trace within <see cref="MaxBufferedSpansPerTrace"/> is never truncated because
    /// of unrelated traffic. Evicted traces are remembered for <see cref="MaxTraceDuration"/>, so their later spans are
    /// dropped instead of being emitted as a fragment of the original trace.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or zero.</exception>
    public int MaxBufferedSpans
    {
        get => _maxBufferedSpans;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxBufferedSpans = value;
        }
    }

    /// <summary>Gets or sets the total size, in bytes, of the spans that can be buffered across all traces. The default is 256 MB.</summary>
    /// <remarks>
    /// The size is the one of the spans, their resources and their scopes serialized in Protobuf. The spans of a request share
    /// their resources and scopes, which are counted once. The size is an approximation of the memory they use: a
    /// <see cref="string"/> uses two bytes per character. Exceeding this limit evicts whole traces, as for
    /// <see cref="MaxBufferedSpans"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or zero.</exception>
    public long MaxBufferedBytes
    {
        get => _maxBufferedBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxBufferedBytes = value;
        }
    }

    /// <summary>Gets or sets what happens to a trace that exceeds <see cref="MaxBufferedSpansPerTrace"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a member of <see cref="OpenTelemetryTailBufferOverflowPolicy"/>.</exception>
    public OpenTelemetryTailBufferOverflowPolicy OverflowPolicy
    {
        get => _overflowPolicy;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The overflow policy is not supported.");

            _overflowPolicy = value;
        }
    }

    public OpenTelemetryTraceTailSampling? ShouldSample { get; set; }

    /// <summary>Gets or sets how often buffered traces are checked for reaching <see cref="MaxTraceDuration"/> or <see cref="DecisionDelay"/>.</summary>
    /// <remarks>
    /// Traces that never receive their root span are evaluated by a background sweep, so they are released even when no
    /// other trace is received. When <see langword="null"/>, the interval is a quarter of <see cref="MaxTraceDuration"/>, or
    /// of <see cref="DecisionDelay"/> when it is set and shorter, and at most one hour.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than one millisecond, or greater than 4,294,967,294 milliseconds (about 49.7 days), the longest period of a timer.</exception>
    public TimeSpan? SweepInterval
    {
        get => _sweepInterval;
        set
        {
            if (value is { } interval)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(interval, MinSweepInterval, nameof(value));
                ArgumentOutOfRangeException.ThrowIfGreaterThan(interval, MaxSweepInterval, nameof(value));
            }

            _sweepInterval = value;
        }
    }

    internal TimeSpan GetSweepInterval()
    {
        if (SweepInterval is { } interval)
            return interval;

        var duration = DecisionDelay > TimeSpan.Zero && DecisionDelay < MaxTraceDuration ? DecisionDelay : MaxTraceDuration;
        return TimeSpan.FromTicks(Math.Clamp(duration.Ticks / 4, MinSweepInterval.Ticks, MaxDefaultSweepInterval.Ticks));
    }
}
