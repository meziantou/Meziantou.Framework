namespace Meziantou.Framework.MediaTags.Internals;

/// <summary>
/// The date a tag stores in full, of which <see cref="MediaTagInfo.Year"/> only exposes the year.
/// </summary>
/// <remarks>
/// A writer stores it again as long as the caller does not change the year, so that a read-modify-write of another field does
/// not reduce the date to a year.
/// </remarks>
internal sealed record RecordingDate(string Value, int Year, RecordingDateSource Source)
{
    private const int YearLength = 4;
    private const string TimestampPattern = "dddd-dd-ddTdd:dd:dd";

    /// <summary>
    /// Sets the year from a date that starts with it. The date of a tag read first is kept, unless this one is the same year
    /// with more details.
    /// </summary>
    /// <returns><see langword="false"/> when the value does not start with a year.</returns>
    public static bool TryApply(MediaTagInfo tags, string value, RecordingDateSource source)
    {
        if (!TryParseYear(value, out var year))
            return false;

        tags.Year ??= year;
        if (tags.Year == year && tags.RecordingDate is not { Value.Length: > YearLength } && (source is not RecordingDateSource.Other || TryGetTimestamp(value, out _)))
            tags.RecordingDate = new RecordingDate(value, year, source);

        return true;
    }

    public static bool TryParseYear(string value, out int year)
    {
        year = 0;
        return value.Length >= YearLength && int.TryParse(value.AsSpan(0, YearLength), NumberStyles.None, CultureInfo.InvariantCulture, out year);
    }

    /// <summary>Gets the date to write, or <see langword="null"/> when the year is not set.</summary>
    public static string? Format(MediaTagInfo tags, RecordingDateSource target)
    {
        if (tags.RecordingDate is { } date && date.Year == tags.Year)
        {
            if (date.Source == target)
                return date.Value;

            // The other tag types do not all accept the free-form dates some of them do.
            if (TryGetTimestamp(date.Value, out var timestamp))
                return timestamp;
        }

        return tags.Year?.ToString("D4", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Gets a date as the ISO 8601 subset of ID3v2.4, from <c>yyyy</c> to <c>yyyy-MM-ddTHH:mm:ss</c>. ID3v2.4 times are in UTC and have no
    /// designator, so it is removed.
    /// </summary>
    private static bool TryGetTimestamp(string value, [NotNullWhen(true)] out string? timestamp)
    {
        timestamp = null;
        var length = value.EndsWith('Z', StringComparison.Ordinal) ? value.Length - 1 : value.Length;
        if (length is not (4 or 7 or 10 or 13 or 16 or 19))
            return false;

        for (var i = 0; i < length; i++)
        {
            var expected = TimestampPattern[i];
            if (expected == 'd' ? !char.IsAsciiDigit(value[i]) : value[i] != expected)
                return false;
        }

        timestamp = value[..length];
        return true;
    }
}
