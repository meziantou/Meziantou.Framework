using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework;

/// <summary>Represents a date and time that can be formatted as a human-readable relative time string (e.g., "2 hours ago", "in 3 days").</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.RelativeDate.Tests/RelativeDateTests.cs" ref:region="RelativeDate_Example" ref:dedent="true">
/// // Basic usage
/// var pastDate = RelativeDate.Get(DateTime.UtcNow.AddHours(-2));
/// Assert.Equal("2 hours ago", pastDate.ToString(null, CultureInfo.InvariantCulture));
///
/// // With localization
/// var date = RelativeDate.Get(DateTime.UtcNow.AddMinutes(-30));
/// Assert.Equal("il y a 30 minutes", date.ToString(null, CultureInfo.GetCultureInfo("fr")));
/// Assert.Equal("30 minutes ago", date.ToString(null, CultureInfo.InvariantCulture));
///
/// // With custom TimeProvider for testing
/// var fakeTimeProvider = new FakeTimeProvider();
/// fakeTimeProvider.SetUtcNow(new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.Zero));
/// var testDate = RelativeDate.Get(new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc), fakeTimeProvider);
/// Assert.Equal("2 hours ago", testDate.ToString(null, CultureInfo.InvariantCulture));
///
/// var futureDate = RelativeDate.Get(new DateTime(2024, 1, 4, 12, 0, 0, DateTimeKind.Utc), fakeTimeProvider);
/// Assert.Equal("in 3 days", futureDate.ToString(null, CultureInfo.InvariantCulture));
/// </code>
/// </example>
/// <remarks>
/// This type provides localized relative date/time strings for multiple languages: Czech, Dutch, English, French, German, Italian, Japanese, Korean, Polish, Portuguese, Russian, Simplified Chinese, Spanish, Traditional Chinese and Turkish.
/// The default localization can be customized by setting <see cref="LocalizationProvider.Current"/>.
/// <para>
/// Equality and ordering are defined over the instant alone. The time provider is display state: two instances that compare equal, and hash the same, can still render differently.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Auto)]
public readonly struct RelativeDate : IComparable, IComparable<RelativeDate>, IEquatable<RelativeDate>, IFormattable
{
    // Keyed by reference: the ResourceManager returns the same string instance for a given text
    private static readonly ConditionalWeakTable<string, CompositeFormat> CompositeFormats = [];

    /// <remarks>
    /// Null on a default instance. A struct cannot intercept its own zero-initialization, so every read must fall back to <see cref="System.TimeProvider.System"/>.
    /// </remarks>
    private TimeProvider? TimeProvider { get; }
    private DateTime DateTime { get; }

    /// <summary>Initializes a new instance of the <see cref="RelativeDate"/> struct with the specified date and time provider.</summary>
    /// <param name="dateTime">The date and time. Must have <see cref="DateTimeKind.Local"/> or <see cref="DateTimeKind.Utc"/>.</param>
    /// <param name="timeProvider">The time provider to use for calculating the relative time. If <see langword="null"/>, <see cref="TimeProvider.System"/> is used. A <see cref="DateTimeKind.Local"/> <paramref name="dateTime"/> is interpreted in this provider's <see cref="TimeProvider.LocalTimeZone"/>. A time skipped by a forward transition is read with the UTC offset in effect just before it.</param>
    /// <exception cref="ArgumentException"><paramref name="dateTime"/> has <see cref="DateTimeKind.Unspecified"/>.</exception>
    public RelativeDate(DateTime dateTime, TimeProvider? timeProvider)
    {
        if (dateTime.Kind == DateTimeKind.Unspecified)
            throw new ArgumentException("Cannot determine if the argument is a local datetime or UTC datetime", nameof(dateTime));

        TimeProvider = timeProvider ?? TimeProvider.System;
        DateTime = dateTime.Kind is DateTimeKind.Local ? ToUniversalTime(dateTime, TimeProvider.LocalTimeZone) : dateTime;

        static DateTime ToUniversalTime(DateTime dateTime, TimeZoneInfo timeZone)
        {
            // ConvertTimeToUtc rejects a Local kind unless the zone is TimeZoneInfo.Local
            var unspecified = DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified);

            // ConvertTimeToUtc throws on a time skipped by a forward transition
            if (timeZone.IsInvalidTime(unspecified))
                return DateTime.SpecifyKind(unspecified - GetUtcOffsetBeforeGap(unspecified, timeZone), DateTimeKind.Utc);

            // A local DateTime remembers which occurrence of a repeated time it is, but only ToUniversalTime reads it, and only for the system time zone
            if (timeZone.Equals(TimeZoneInfo.Local))
                return dateTime.ToUniversalTime();

            return TimeZoneInfo.ConvertTimeToUtc(unspecified, timeZone);
        }

        // The zone's base offset is the current one, and GetUtcOffset can return it for a skipped time of the past.
        // The offset of the last valid time before the gap is the one that applied at that date.
        static TimeSpan GetUtcOffsetBeforeGap(DateTime skippedTime, TimeZoneInfo timeZone)
        {
            var time = skippedTime;
            do
            {
                time = time.AddMinutes(-30);
            }
            while (timeZone.IsInvalidTime(time));

            return timeZone.GetUtcOffset(time);
        }
    }

    /// <summary>Initializes a new instance of the <see cref="RelativeDate"/> struct with the specified date and system time provider.</summary>
    /// <param name="dateTime">The date and time. Must have <see cref="DateTimeKind.Local"/> or <see cref="DateTimeKind.Utc"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="dateTime"/> has <see cref="DateTimeKind.Unspecified"/>.</exception>
    public RelativeDate(DateTime dateTime)
        : this(dateTime, timeProvider: null)
    {
    }

    /// <summary>Creates a <see cref="RelativeDate"/> from a <see cref="DateTime"/> using the system time provider.</summary>
    /// <param name="dateTime">The date and time. Must have <see cref="DateTimeKind.Local"/> or <see cref="DateTimeKind.Utc"/>.</param>
    /// <returns>A new <see cref="RelativeDate"/> instance.</returns>
    /// <exception cref="ArgumentException"><paramref name="dateTime"/> has <see cref="DateTimeKind.Unspecified"/>.</exception>
    public static RelativeDate Get(DateTime dateTime) => new(dateTime);

    /// <summary>Creates a <see cref="RelativeDate"/> from a <see cref="DateTimeOffset"/> using the system time provider.</summary>
    /// <param name="dateTime">The date and time offset.</param>
    /// <returns>A new <see cref="RelativeDate"/> instance.</returns>
    public static RelativeDate Get(DateTimeOffset dateTime) => new(dateTime.UtcDateTime);

    /// <summary>Creates a <see cref="RelativeDate"/> from a <see cref="DateTime"/> with a custom time provider.</summary>
    /// <param name="dateTime">The date and time. Must have <see cref="DateTimeKind.Local"/> or <see cref="DateTimeKind.Utc"/>.</param>
    /// <param name="timeProvider">The time provider to use for calculating the relative time. If <see langword="null"/>, <see cref="TimeProvider.System"/> is used.</param>
    /// <returns>A new <see cref="RelativeDate"/> instance.</returns>
    /// <exception cref="ArgumentException"><paramref name="dateTime"/> has <see cref="DateTimeKind.Unspecified"/>.</exception>
    public static RelativeDate Get(DateTime dateTime, TimeProvider? timeProvider) => new(dateTime, timeProvider);

    /// <summary>Creates a <see cref="RelativeDate"/> from a <see cref="DateTimeOffset"/> with a custom time provider.</summary>
    /// <param name="dateTime">The date and time offset.</param>
    /// <param name="timeProvider">The time provider to use for calculating the relative time. If <see langword="null"/>, <see cref="TimeProvider.System"/> is used.</param>
    /// <returns>A new <see cref="RelativeDate"/> instance.</returns>
    public static RelativeDate Get(DateTimeOffset dateTime, TimeProvider? timeProvider) => new(dateTime.UtcDateTime, timeProvider);

    /// <summary>Returns a localized string representation of the relative date (e.g., "2 hours ago", "in 3 days").</summary>
    /// <returns>A localized relative date string.</returns>
    public override string ToString() => ToString(format: null, formatProvider: null);

    /// <summary>Formats the relative date using the specified format and culture.</summary>
    /// <param name="format">The format string. Only <see langword="null"/>, an empty string and <c>"G"</c> are supported; the output does not vary between them.</param>
    /// <param name="formatProvider">An <see cref="IFormatProvider"/> that supplies culture-specific formatting information, typically a <see cref="CultureInfo"/>. A provider that returns a <see cref="CultureInfo"/> from <see cref="IFormatProvider.GetFormat(Type)"/> is also honored. When <see langword="null"/>, <see cref="CultureInfo.CurrentUICulture"/> is used.</param>
    /// <returns>A localized relative date string.</returns>
    /// <exception cref="FormatException"><paramref name="format"/> is not <see langword="null"/>, empty or <c>"G"</c>.</exception>
    /// <remarks>
    /// The method returns strings like:
    /// <list type="bullet">
    /// <item><description>"now" - for the current moment</description></item>
    /// <item><description>"one second ago" / "in one second" - for ±1 second</description></item>
    /// <item><description>"X seconds ago" / "in X seconds" - for &lt;1 minute</description></item>
    /// <item><description>"a minute ago" / "in a minute" - for 1-2 minutes</description></item>
    /// <item><description>"X minutes ago" / "in X minutes" - for &lt;45 minutes</description></item>
    /// <item><description>"an hour ago" / "in an hour" - for 45-120 minutes</description></item>
    /// <item><description>"X hours ago" / "in X hours" - for 2-24 hours</description></item>
    /// <item><description>"yesterday" / "tomorrow" - for 24-48 hours</description></item>
    /// <item><description>"X days ago" / "in X days" - for &lt;30 days</description></item>
    /// <item><description>"one month ago" / "in one month" - for 30-60 days</description></item>
    /// <item><description>"X months ago" / "in X months" - for &lt;365 days</description></item>
    /// <item><description>"one year ago" / "in one year" - for 365-730 days</description></item>
    /// <item><description>"X years ago" / "in X years" - for ≥730 days</description></item>
    /// </list>
    /// </remarks>
    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        if (!string.IsNullOrEmpty(format) && !string.Equals(format, "G", StringComparison.Ordinal))
            throw new FormatException($"The '{format}' format string is not supported");

        // TimeProvider is null on a default instance: structs cannot intercept their own zero-initialization
        var now = (TimeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        var delta = now - DateTime;
        var culture = GetCulture(formatProvider);

        if (delta < TimeSpan.Zero)
        {
            delta = -delta;
            if (delta < TimeSpan.FromMinutes(1))
            {
                return delta.Seconds <= 1 ?
                    GetString("InOneSecond", culture) :
                    GetString("InManySeconds", culture, delta.Seconds);
            }

            if (delta < TimeSpan.FromMinutes(2))
                return GetString("InAMinute", culture);

            if (delta < TimeSpan.FromMinutes(45))
                return GetString("InManyMinutes", culture, delta.Minutes);

            if (delta < TimeSpan.FromMinutes(120))
                return GetString("InAnHour", culture);

            if (delta < TimeSpan.FromHours(24))
                return GetString("InManyHours", culture, delta.Hours);

            if (delta < TimeSpan.FromHours(48))
                return GetString("Tomorrow", culture);

            if (delta < TimeSpan.FromDays(30))
                return GetString("InManyDays", culture, delta.Days);

            if (delta < TimeSpan.FromDays(365)) // We don't care about leap year
            {
                var months = Convert.ToInt32(Math.Floor((double)delta.Days / 30));
                return months <= 1 ?
                    GetString("InOneMonth", culture) :
                    GetString("InManyMonths", culture, months);
            }
            else
            {
                var years = Convert.ToInt32(Math.Floor((double)delta.Days / 365));
                return years <= 1 ?
                    GetString("InOneYear", culture) :
                    GetString("InManyYears", culture, years);
            }
        }

        if (delta == TimeSpan.Zero)
            return GetString("Now", culture);

        if (delta < TimeSpan.FromMinutes(1))
        {
            return delta.Seconds <= 1 ?
                GetString("OneSecondAgo", culture) :
                GetString("ManySecondsAgo", culture, delta.Seconds);
        }

        if (delta < TimeSpan.FromMinutes(2))
            return GetString("AMinuteAgo", culture);

        if (delta < TimeSpan.FromMinutes(45))
            return GetString("ManyMinutesAgo", culture, delta.Minutes);

        if (delta < TimeSpan.FromMinutes(120))
            return GetString("AnHourAgo", culture);

        if (delta < TimeSpan.FromHours(24))
            return GetString("ManyHoursAgo", culture, delta.Hours);

        if (delta < TimeSpan.FromHours(48))
            return GetString("Yesterday", culture);

        if (delta < TimeSpan.FromDays(30))
            return GetString("ManyDaysAgo", culture, delta.Days);

        if (delta < TimeSpan.FromDays(365)) // We don't care about leap year
        {
            var months = Convert.ToInt32(Math.Floor((double)delta.Days / 30));
            return months <= 1 ?
                GetString("OneMonthAgo", culture) :
                GetString("ManyMonthsAgo", culture, months);
        }
        else
        {
            var years = Convert.ToInt32(Math.Floor((double)delta.Days / 365));
            return years <= 1 ?
                GetString("OneYearAgo", culture) :
                GetString("ManyYearsAgo", culture, years);
        }
    }

    private static CultureInfo GetCulture(IFormatProvider? formatProvider)
    {
        if (formatProvider is CultureInfo culture)
            return culture;

        // A provider wrapping a culture can surrender it, which "as CultureInfo" alone would miss
        if (formatProvider?.GetFormat(typeof(CultureInfo)) is CultureInfo providedCulture)
            return providedCulture;

        // Resources are looked up by UI culture, so the same culture must format the count
        return CultureInfo.CurrentUICulture;
    }

    private static string GetString(string name, CultureInfo culture) => LocalizationProvider.Current.GetString(name, culture);

    private static string GetString(string name, CultureInfo culture, int value)
    {
        var provider = LocalizationProvider.Current;
        var format = GetPluralSuffix(culture, value) is { } suffix ? provider.GetString(name + suffix, culture) : null;

        // The text without a suffix is for the other counts, and for the units that have a single form
        if (string.IsNullOrEmpty(format))
        {
            format = provider.GetString(name, culture);
        }

        // A custom provider can create a new string on each call, so parsing and caching its texts could cost more than boxing the value
        if (!ReferenceEquals(provider, ResxLocalizationProvider.Instance))
            return string.Format(culture, format, value);

        if (!CompositeFormats.TryGetValue(format, out var compositeFormat))
        {
            compositeFormat = CompositeFormat.Parse(format);
            CompositeFormats.TryAdd(format, compositeFormat);
        }

        return string.Format(culture, compositeFormat, value);
    }

    /// <summary>Gets the suffix of the resource to use for a count, or <see langword="null"/> for the resource without a suffix.</summary>
    /// <remarks>The rules are the ones of the Unicode CLDR for integers: https://www.unicode.org/cldr/charts/latest/supplemental/language_plural_rules.html</remarks>
    private static string? GetPluralSuffix(CultureInfo culture, int value)
    {
        return culture.TwoLetterISOLanguageName switch
        {
            "cs" or "sk" => value is >= 2 and <= 4 ? "_Few" : null,
            "pl" => IsSlavicFew(value) ? "_Few" : null,
            "be" or "ru" or "uk" when value % 10 is 1 && value % 100 is not 11 => "_One",
            "be" or "ru" or "uk" => IsSlavicFew(value) ? "_Few" : null,
            _ => null,
        };

        static bool IsSlavicFew(int value) => value % 10 is >= 2 and <= 4 && value % 100 is not (>= 12 and <= 14);
    }

    int IComparable.CompareTo(object? obj) => obj switch
    {
        null => 1,
        RelativeDate rd => CompareTo(rd),
        _ => throw new ArgumentException($"Object must be of type {nameof(RelativeDate)}", nameof(obj)),
    };

    /// <summary>Compares this instance to another <see cref="RelativeDate"/> and returns an integer that indicates their relative order.</summary>
    /// <param name="other">The <see cref="RelativeDate"/> to compare with this instance.</param>
    /// <returns>
    /// A value less than zero if this instance is earlier than <paramref name="other"/>;
    /// zero if they represent the same date and time;
    /// greater than zero if this instance is later than <paramref name="other"/>.
    /// </returns>
    /// <remarks>Only the instant is compared. The time provider is display state and takes no part in the ordering.</remarks>
    public int CompareTo(RelativeDate other) => DateTime.CompareTo(other.DateTime);

    /// <summary>Determines whether the specified object is a <see cref="RelativeDate"/> equal to the current instance.</summary>
    /// <remarks>Only the instant is compared, so two equal instances built with different time providers can still produce different strings from <see cref="ToString()"/>.</remarks>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is RelativeDate date && Equals(date);

    /// <summary>Determines whether the specified <see cref="RelativeDate"/> is equal to the current instance.</summary>
    /// <remarks>Only the instant is compared, so two equal instances built with different time providers can still produce different strings from <see cref="ToString()"/>.</remarks>
    public bool Equals(RelativeDate other) => DateTime == other.DateTime;

    /// <summary>Returns a hash code derived from the instant, consistent with <see cref="Equals(RelativeDate)"/>.</summary>
    public override int GetHashCode() => HashCode.Combine(DateTime);

    /// <summary>Determines whether two <see cref="RelativeDate"/> instances are equal.</summary>
    public static bool operator ==(RelativeDate date1, RelativeDate date2) => date1.Equals(date2);

    /// <summary>Determines whether two <see cref="RelativeDate"/> instances are not equal.</summary>
    public static bool operator !=(RelativeDate date1, RelativeDate date2) => !(date1 == date2);

    /// <summary>Determines whether one <see cref="RelativeDate"/> is less than another.</summary>
    public static bool operator <(RelativeDate left, RelativeDate right) => left.CompareTo(right) < 0;

    /// <summary>Determines whether one <see cref="RelativeDate"/> is less than or equal to another.</summary>
    public static bool operator <=(RelativeDate left, RelativeDate right) => left.CompareTo(right) <= 0;

    /// <summary>Determines whether one <see cref="RelativeDate"/> is greater than another.</summary>
    public static bool operator >(RelativeDate left, RelativeDate right) => left.CompareTo(right) > 0;

    /// <summary>Determines whether one <see cref="RelativeDate"/> is greater than or equal to another.</summary>
    public static bool operator >=(RelativeDate left, RelativeDate right) => left.CompareTo(right) >= 0;
}
