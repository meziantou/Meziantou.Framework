namespace Meziantou.Framework.Charts;

/// <summary>A linear, log, power, symlog or time scale with its domain.</summary>
internal sealed class ResolvedContinuousScale : ResolvedScale
{
    // The largest magnitude of a position. The marks compute sizes from the positions, such as the width of a bar from the
    // distance between two of them, and these sizes overflow when the positions are close to the largest double.
    private const double MaxPosition = 1e300;

    private readonly double _parameter;
    private readonly bool _nice;
    private readonly bool _clamp;
    private readonly bool _reverse;
    private readonly double _dataStart;
    private readonly double _dataEnd;
    private readonly ContinuousScale? _options;
    private readonly TimeZoneInfo? _timeZone;
    private double _t0;
    private double _t1;
    private int _tickCount = 10;

    public ResolvedContinuousScale(ContinuousTransformKind transform, ChannelKind kind, double start, double end, ContinuousScale? options, double parameter, bool nice)
    {
        Transform = transform;
        Kind = kind;
        _dataStart = start;
        _dataEnd = end;
        _options = options;
        _timeZone = (options as TimeScale)?.TimeZone;
        _parameter = parameter;
        _nice = nice;
        _clamp = options?.Clamp ?? false;
        _reverse = options?.Reverse ?? false;
        DomainStart = start;
        DomainEnd = end;
        UpdateTransformedDomain();
    }

    public ContinuousTransformKind Transform { get; }

    public ChannelKind Kind { get; }

    /// <summary>Gets the largest magnitude of the values that have a position.</summary>
    public double MaxMagnitude { get; init; } = double.PositiveInfinity;

    public double DomainStart { get; private set; }

    public double DomainEnd { get; private set; }

    public override bool IsOrdinal => false;

    public override double Baseline
    {
        get
        {
            var min = Math.Min(DomainStart, DomainEnd);
            var zero = Transform is ContinuousTransformKind.Log ? min : Math.Clamp(0, min, Math.Max(DomainStart, DomainEnd));
            var position = MapNumber(zero);

            // 0 maps to infinity on a power scale with a negative exponent
            return double.IsNaN(position) ? MapNumber(min) : position;
        }
    }

    public override double Map(ChannelValues values, int index) => values.IsContinuous ? MapNumber(values.Numbers[index]) : double.NaN;

    public double MapNumber(double value)
    {
        if (double.IsNaN(value) || Math.Abs(value) > MaxMagnitude)
            return double.NaN;

        // A value whose transform is infinite (0 on a power scale with a negative exponent, a huge value raised to a
        // power) has no position, as a value the transform does not accept
        var t = Apply(value);
        if (!double.IsFinite(t))
            return double.NaN;

        var ratio = _t1 == _t0 ? 0.5 : (t - _t0) / (_t1 - _t0);
        if (_clamp)
        {
            ratio = Math.Clamp(ratio, 0, 1);
        }

        var (start, end) = _reverse ? (RangeEnd, RangeStart) : (RangeStart, RangeEnd);
        var position = start + (ratio * (end - start));
        return Math.Abs(position) <= MaxPosition ? position : double.NaN;
    }

    public override IReadOnlyList<Tick> GetTicks()
    {
        var min = Math.Min(DomainStart, DomainEnd);
        var max = Math.Max(DomainStart, DomainEnd);
        double[] values;
        var isLog = false;
        Func<double, string>? explicitFormat = null;
        if (_options?.Ticks is { } explicitTicks)
        {
            values = [.. explicitTicks];

            // The first two ticks say nothing about the decimals of the others
            explicitFormat = NumberFormats.ForValues(values, aligned: Transform is not ContinuousTransformKind.Log);
        }
        else
        {
            values = [];
            if (Transform is ContinuousTransformKind.Log)
            {
                values = TickGenerator.LogTicks(min, max, _parameter, _tickCount);
                isLog = values.Length >= 2;
            }

            // Inside a power of the base, a log scale has the ticks of a linear scale
            if (!isLog)
            {
                values = Kind switch
                {
                    ChannelKind.Time => GetTimeTicks(min, max),
                    ChannelKind.Duration or ChannelKind.TimeOfDay => TickGenerator.DurationTicks(min, max, _tickCount),
                    _ => TickGenerator.Ticks(min, max, _tickCount),
                };
            }
        }

        var step = values.Length > 1 ? Math.Abs(values[1] - values[0]) : Math.Abs(max - min) / Math.Max(1, _tickCount);
        var tolerance = Math.Abs(max - min) * 1e-9;
        var result = new List<Tick>(values.Length);
        foreach (var value in values)
        {
            // The times out of the range of DateTime have no tick
            if (value < min - tolerance || value > max + tolerance || (Kind is ChannelKind.Time && !TimeFormats.IsInRange(value)))
                continue;

            var position = MapNumber(value);
            if (double.IsNaN(position))
                continue;

            result.Add(new Tick(position, Format(value, step, isLog, explicitFormat)));
        }

        return result;
    }

    private string Format(double value, double step, bool isLog, Func<double, string>? explicitFormat)
    {
        if (_options is TimeScale { TimeFormat: { } timeFormat })
        {
            var time = new DateTimeOffset(TimeFormats.FromMilliseconds(value), TimeSpan.Zero);
            return timeFormat(_timeZone is null ? time : TimeZoneInfo.ConvertTime(time, _timeZone));
        }

        if (_options?.TickFormat is { } format)
            return format(value);

        return Kind switch
        {
            ChannelKind.Time => TimeFormats.FormatTick(ToTimeZone(value)),
            ChannelKind.Duration => DurationFormats.Format(value),
            ChannelKind.TimeOfDay => DurationFormats.FormatTimeOfDay(value) ?? DurationFormats.Format(value),
            _ when explicitFormat is not null => explicitFormat(value),
            _ when isLog => NumberFormats.Default(value),
            _ => NumberFormats.ForStep(value, step),
        };
    }

    private double[] GetTimeTicks(double min, double max)
    {
        if (_timeZone is null)
            return TickGenerator.TimeTicks(min, max, _tickCount);

        // The ticks of the calendar of the time zone. The clock can go back between the two ends of the domain, so the
        // ticks are those between the ends with the offset of each of them.
        var interval = TimeInterval.Choose(min, max, _tickCount);
        double[] offsets = [ToTimeZone(min) - min, ToTimeZone(max) - max];
        var clockTicks = offsets.Distinct().SelectMany(offset => interval.Range(min + offset, max + offset)).Distinct();

        // The clock shows the times of a repeated hour twice: both are ticks, unless the ticks are further apart (a day that
        // starts twice has a single tick). The ticks of the hour a change of offset skips are the same instants as those of
        // the next one.
        var occurrences = interval.Duration <= TimeSpan.FromHours(1).TotalMilliseconds ? int.MaxValue : 1;
        return [.. clockTicks.SelectMany(tick => FromTimeZone(tick).Where(instant => instant >= min && instant <= max).Order().Take(occurrences)).Distinct().Order()];
    }

    /// <summary>Converts an instant to the clock of the time zone of the axis. The times out of the range of <see cref="DateTime"/> stay as they are.</summary>
    private double ToTimeZone(double value)
        => _timeZone is null || !TimeFormats.IsInRange(value) ? value : value + _timeZone.GetUtcOffset(TimeFormats.FromMilliseconds(value)).TotalMilliseconds;

    /// <summary>Converts a time of the clock of the time zone of the axis to the instants when the clock shows it: two of them in the hour that is repeated when the clock goes back.</summary>
    private double[] FromTimeZone(double value)
    {
        if (_timeZone is null || !TimeFormats.IsInRange(value))
            return [value];

        var time = DateTime.SpecifyKind(TimeFormats.FromMilliseconds(value), DateTimeKind.Unspecified);
        TimeSpan[] offsets = _timeZone.IsAmbiguousTime(time) ? _timeZone.GetAmbiguousTimeOffsets(time) : [_timeZone.GetUtcOffset(time)];
        return Array.ConvertAll(offsets, offset => value - offset.TotalMilliseconds);
    }

    protected override void OnConfigure(int tickCount)
    {
        _tickCount = _options?.TickCount ?? tickCount;
        DomainStart = _dataStart;
        DomainEnd = _dataEnd;
        if (_nice)
        {
            ApplyNice();
        }

        UpdateTransformedDomain();
    }

    private void ApplyNice()
    {
        var start = DomainStart;
        var end = DomainEnd;
        switch (Transform)
        {
            case ContinuousTransformKind.Log:
                start = Math.Pow(_parameter, Math.Floor(Math.Log(start, _parameter) + 1e-9));
                end = Math.Pow(_parameter, Math.Ceiling(Math.Log(end, _parameter) - 1e-9));
                break;

            case not ContinuousTransformKind.Log when Kind is ChannelKind.Time:
                var interval = TimeInterval.Choose(start, end, _tickCount);

                // In a repeated hour, the instant that keeps the values in the domain
                start = FromTimeZone(interval.Floor(ToTimeZone(start))).Where(instant => instant <= start).DefaultIfEmpty(start).Max();
                end = FromTimeZone(interval.Ceiling(ToTimeZone(end))).Where(instant => instant >= end).DefaultIfEmpty(end).Min();
                break;

            case not ContinuousTransformKind.Log when Kind is ChannelKind.Duration or ChannelKind.TimeOfDay:
                (start, end) = TickGenerator.NiceDuration(start, end, _tickCount);
                break;

            default:
                (start, end) = TickGenerator.Nice(start, end, _tickCount);
                break;
        }

        // A bound the user set is kept
        DomainStart = HasExplicitStart() ? DomainStart : start;
        DomainEnd = HasExplicitEnd() ? DomainEnd : end;
    }

    private bool HasExplicitStart() => _options is TimeScale { Start: not null } || GetBound(_options?.Minimum, Transform) is not null;

    private bool HasExplicitEnd() => _options is TimeScale { End: not null } || GetBound(_options?.Maximum, Transform) is not null;

    /// <summary>Returns a bound of the domain, or <see langword="null"/> when it is not set or when the scale cannot accept it: a log scale has no position for zero.</summary>
    internal static double? GetBound(double? bound, ContinuousTransformKind transform) => transform is ContinuousTransformKind.Log && bound <= 0 ? null : bound;

    private void UpdateTransformedDomain()
    {
        _t0 = Apply(DomainStart);
        _t1 = Apply(DomainEnd);
    }

    private double Apply(double value)
    {
        return Transform switch
        {
            ContinuousTransformKind.Log => value > 0 ? Math.Log(value) : double.NaN,
            ContinuousTransformKind.Pow => value < 0 ? -Math.Pow(-value, _parameter) : Math.Pow(value, _parameter),
            ContinuousTransformKind.Symlog => double.IsNaN(value) ? double.NaN : Math.Sign(value) * Math.Log(1 + Math.Abs(value / _parameter)),
            _ => value,
        };
    }
}
