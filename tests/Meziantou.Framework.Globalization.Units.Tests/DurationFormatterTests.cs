using System.Globalization;

namespace Meziantou.Framework.Globalization.Tests;

public sealed class DurationFormatterTests
{
    public static TheoryData<string, DurationStyle> DifferentialCases
    {
        get
        {
            var data = new TheoryData<string, DurationStyle>();
            foreach (var locale in new[] { "en", "fr", "de", "ru", "ar", "ja", "zh", "hi", "pl", "es", "fa", "da" })
            {
                foreach (var style in new[] { DurationStyle.Short, DurationStyle.Long, DurationStyle.Narrow, DurationStyle.Digital })
                {
                    data.Add(locale, style);
                }
            }

            return data;
        }
    }

    [Fact]
    public void Usage()
    {
        #region DurationFormatter_Usage
        var duration = new TimeSpan(hours: 1, minutes: 30, seconds: 0);
        Assert.Equal("1 hr, 30 min", DurationFormatter.Get("en").Format(duration));
        Assert.Equal("1 hour, 30 minutes", DurationFormatter.Get("en", DurationStyle.Long).Format(duration));
        Assert.Equal("1:30:00", DurationFormatter.Get("en", DurationStyle.Digital).Format(duration));
        #endregion
    }

    [Fact]
    public void FractionalDigits()
    {
        #region DurationFormatter_FractionalDigits
        var duration = new TimeSpan(days: 0, hours: 0, minutes: 2, seconds: 5, milliseconds: 250);
        Assert.Equal("0:02:05.25", DurationFormatter.Get("en", DurationStyle.Digital).Format(duration));
        Assert.Equal("0:02:05.250", DurationFormatter.Get("en", DurationStyle.Digital, fractionalDigits: 3).Format(duration));
        Assert.Equal("0:02:05", DurationFormatter.Get("en", DurationStyle.Digital, fractionalDigits: 0).Format(duration));
        #endregion
    }

    [Fact]
    public void Values()
    {
        #region DurationFormatter_Values
        var formatter = DurationFormatter.Get("en");
        Assert.Equal("2 days, 3 hr", formatter.Format(new TimeSpan(2, 3, 0, 0)));
        Assert.Equal("-1 hr, 30 min", formatter.Format(TimeSpan.FromMinutes(-90)));
        Assert.Equal("", formatter.Format(TimeSpan.Zero));
        #endregion

        Assert.Equal("1 ms, 500 μs", formatter.Format(TimeSpan.FromTicks(15_000)));
        Assert.Equal("-0:01:30", DurationFormatter.Get("en", DurationStyle.Digital).Format(TimeSpan.FromSeconds(-90)));
        Assert.Equal("0:00:00", DurationFormatter.Get("en", DurationStyle.Digital).Format(TimeSpan.Zero));
        Assert.Equal("10,675,199 days, 2 hr, 48 min, 5 sec, 477 ms, 580 μs, 700 ns", formatter.Format(TimeSpan.MaxValue));
        Assert.Equal("-10,675,199 days, 2 hr, 48 min, 5 sec, 477 ms, 580 μs, 800 ns", formatter.Format(TimeSpan.MinValue));
    }

    [Theory]
    [MemberData(nameof(DifferentialCases))]
    public void Format_SameAsIntlDurationFormat(string locale, DurationStyle style)
    {
        var formatter = DurationFormatter.Get(locale, style);
        var styleName = style.ToString().ToLowerInvariant();
        foreach (var value in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(90), new TimeSpan(3, 4, 5, 6, 789), TimeSpan.FromTicks(-123_456_789), new TimeSpan(21, 0, 0, 2), TimeSpan.FromHours(-5), new TimeSpan(-1, -2, 0, 0) })
        {
            var js = string.Create(CultureInfo.InvariantCulture, $"{{ days: {value.Days}, hours: {value.Hours}, minutes: {value.Minutes}, seconds: {value.Seconds}, milliseconds: {value.Milliseconds}, microseconds: {value.Microseconds}, nanoseconds: {value.Nanoseconds} }}");
            var expected = IntlOracle.Evaluate($"new Intl.DurationFormat('{locale}', {{ style: '{styleName}' }}).format({js})");
            Assert.Equal(expected, formatter.Format(value));
        }
    }

    [Fact]
    public void Get()
    {
        var formatter = DurationFormatter.Get(CultureInfo.InvariantCulture, DurationStyle.Narrow, fractionalDigits: 2);
        Assert.Equal("und", formatter.Locale);
        Assert.Equal("latn", formatter.NumberingSystem);
        Assert.Equal(DurationStyle.Narrow, formatter.Style);
        Assert.Equal(2, formatter.FractionalDigits);
        Assert.Same(DurationFormatter.Get("fr-FR"), DurationFormatter.Get("fr"));
        Assert.Equal("49.0.0", DurationFormatter.CldrVersion);
        Assert.Throws<ArgumentNullException>(() => DurationFormatter.Get((string)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => DurationFormatter.Get("en", (DurationStyle)4));
        Assert.Throws<ArgumentOutOfRangeException>(() => DurationFormatter.Get("en", fractionalDigits: 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => DurationFormatter.Get("en", fractionalDigits: -1));
    }
}
