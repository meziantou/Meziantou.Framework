namespace Meziantou.Framework.Ntp;

/// <summary>
/// Configuration options for <see cref="NtpClient.MeasureAsync(NtpMeasurementOptions?, CancellationToken)"/> and
/// <see cref="NtpClient.MeasureAsync(IEnumerable{NtpClient}, NtpMeasurementOptions?, CancellationToken)"/>.
/// </summary>
public sealed class NtpMeasurementOptions
{
    internal static NtpMeasurementOptions Default { get; } = new();

    /// <summary>Gets or sets the number of queries sent to each server. Default is 4.</summary>
    /// <remarks>
    /// The sample with the shortest round-trip delay is the most accurate: the more samples, the more likely one of them
    /// had no queuing delay. RFC 5905 keeps the last 8. No more queries are sent to a server that refuses one
    /// (<see cref="NtpKissOfDeathException"/>).
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int SampleCount
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 4;

    /// <summary>Gets or sets the delay between two queries to the same server. Default is 2 seconds.</summary>
    /// <remarks>
    /// Public NTP servers rate-limit their clients: a burst of queries without delay can get a <c>RATE</c>
    /// Kiss-o'-Death reply, which ends the measurement of the server. The 2 seconds of the default are what ntpd uses for its initial burst.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan SampleInterval
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            field = value;
        }
    } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Gets or sets the largest <see cref="NtpServerMeasurement.RootDistance"/> of a server that takes part in the selection
    /// of a measurement of several servers. Default is 1.5 seconds. Use <see cref="TimeSpan.MaxValue"/> for no limit.
    /// </summary>
    /// <remarks>
    /// The root distance is the maximum error of the offset of a server. A server whose error is large agrees with every
    /// other one, so it would complete a majority that does not exist: it is rejected instead, as RFC 5905 requires
    /// (section 10), and is listed in <see cref="NtpClockMeasurement.RejectedServers"/>. Increase the value to use servers
    /// that are far away or not accurate. It does not apply to a measurement of a single server.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or zero.</exception>
    public TimeSpan MaximumRootDistance
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            field = value;
        }
    } = TimeSpan.FromSeconds(1.5);
}
