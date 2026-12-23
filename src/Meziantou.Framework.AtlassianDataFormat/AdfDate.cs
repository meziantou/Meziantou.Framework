using System.Globalization;

namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>Represents a date.</summary>
public sealed class AdfDate : AdfNode
{
    // The values between these limits are read as seconds: in seconds, the limits are in the years 1653 and 2286, and in
    // milliseconds, less than four months before and after the Unix epoch.
    private const long MinSecondsValue = -10_000_000_000L;
    private const long MaxSecondsValue = 10_000_000_000L;

    // Range accepted by DateTimeOffset.FromUnixTimeMilliseconds.
    private const long MinUnixMilliseconds = -62_135_596_800_000L;
    private const long MaxUnixMilliseconds = 253_402_300_799_999L;

    /// <inheritdoc />
    public override AdfNodeKind Kind => AdfNodeKind.Date;

    /// <summary>Gets the date, as the number of milliseconds since the Unix epoch.</summary>
    public required string Timestamp { get; init; }

    /// <summary>
    /// Converts <see cref="Timestamp"/> to a <see cref="DateTimeOffset"/>, or returns
    /// <see langword="null"/> when it does not hold a number or the date is outside the range of
    /// <see cref="DateTimeOffset"/>.
    /// </summary>
    /// <remarks>
    /// The Atlassian documentation shows an example that looks like a number of seconds, but the
    /// APIs return milliseconds. Values small enough to be implausible as milliseconds are read as
    /// seconds.
    /// </remarks>
    public DateTimeOffset? GetDateTimeOffset()
    {
        if (!long.TryParse(Timestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return null;

        if (value is > MinSecondsValue and < MaxSecondsValue)
            return DateTimeOffset.FromUnixTimeSeconds(value);

        return value is >= MinUnixMilliseconds and <= MaxUnixMilliseconds
            ? DateTimeOffset.FromUnixTimeMilliseconds(value)
            : null;
    }
}
