using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Microsoft.AspNetCore.Components;

namespace Meziantou.AspNetCore.Components.Fuzz;

/// <summary>The components and the services that read the values of the browser: the inputs and the query string.</summary>
public static partial class ComponentsFuzzTargets
{
    private static readonly string[] DangerousSchemes = ["javascript:", "vbscript:", "data:"];

    private static readonly string[] Tokens =
    [
        "javascript", "JavaScript", "vbscript", "data", "http", "https", "mailto", ":", "//", "/", "?", "#", "+", "-", ".", "%3A",
        "\t", "\n", "\r", " ", "\0", "\u0001", "\u001F", "\u007F", "\u00A0", "\u017F", "\u0131", "\u212A", "\uFF1A",
    ];

    private static readonly string[] DateTimeTokens = ["2024-01-02", "0001-01-01", "9999-12-31", "2024-02-29", "T", "00:00", "23:59", "03:04", ":00", ":59", ".", ".123", ".9999999", "Z", "+01:00", "-"];

    private static readonly string[] QueryStringTokens = ["Texts=", "Numbers=", "Days=", "DayList=", "&", "=", "+", "%20", "%26", "%00", "%F0%9F%98%80", "Monday", "Friday,Monday", "-1", "7", "2147483648", "other=1"];

    private static readonly TimeSpan[] DaylightDeltas = [TimeSpan.FromHours(1), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)];

    private static readonly string[] Steps = ["", "60", "1", "0.001", "any"];

    /// <summary>
    /// <see cref="InputUrl{TValue}"/> rejects the URLs whose scheme executes a script, read as a browser reads it, and accepts
    /// every other value unchanged: the value is rejected exactly when a reference made from the steps of the URL Standard finds a dangerous scheme, an
    /// accepted string is the value itself, and an accepted <see cref="Uri"/> that is absolute has none of these schemes.
    /// </summary>
    [FuzzTarget("aspnetcore-components-inputurl")]
    [FuzzSeedSource(nameof(GetInputUrlSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void InputUrlValue(string value)
    {
        var dangerous = HasDangerousSchemeReference(value);

        var stringAccepted = UrlInput<string>.TryParse(value, out var stringResult);
        FuzzAssert.Equal(!dangerous, stringAccepted, "InputUrl<string> and the URL Standard disagree on the scheme");
        if (stringAccepted)
        {
            FuzzAssert.Equal(value, stringResult, "InputUrl<string> changed the value");
        }

        var uriAccepted = UrlInput<Uri>.TryParse(value, out var uriResult);
        FuzzAssert.Equal(!dangerous && IsValidUri(value), uriAccepted, "InputUrl<Uri> accepts a different set of values");
        if (uriAccepted)
        {
            FuzzAssert.True(uriResult is not null, "InputUrl<Uri> accepted the value without a result");
            if (uriResult.IsAbsoluteUri)
            {
                FuzzAssert.False(DangerousSchemes.Any(scheme => string.Equals(uriResult.Scheme + ":", scheme, StringComparison.OrdinalIgnoreCase)), "InputUrl<Uri> accepted a dangerous absolute URI");
            }
        }
    }

    /// <summary>A value of the browser is read as a valid date, and the text displayed for it is read back as the same date.</summary>
    [FuzzTarget("aspnetcore-components-inputdatetime-parse", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetInputDateTimeParseSeeds))]
    [FuzzDictionary(nameof(DateTimeTokens))]
    internal static void InputDateTimeParse(short offsetInMinutes, string value)
    {
        var offset = GetOffset(offsetInMinutes);
        var accepted = DateTimeInput<DateTime>.TryParse(value, offset, out var dateTime);
        if (accepted)
        {
            FuzzAssert.Equal(DateTimeKind.Unspecified, dateTime.Kind, "The kind of the date");
            FuzzAssert.True(DateTimeInput<DateTime>.TryParse(DateTimeInput<DateTime>.Format(dateTime, offset, "any"), offset, out var second) && dateTime == second, "The displayed date is another date");
        }

        var offsetAccepted = DateTimeInput<DateTimeOffset>.TryParse(value, offset, out var dateTimeOffset);
        FuzzAssert.True(accepted || !offsetAccepted, "InputDateTime<DateTimeOffset> accepts more values than InputDateTime<DateTime>");
        if (offsetAccepted)
        {
            FuzzAssert.Equal(dateTime, dateTimeOffset.DateTime, "The date and time in the offset");
            FuzzAssert.Equal(offset, dateTimeOffset.Offset, "The offset");
        }
        else if (accepted)
        {
            var utcTicks = dateTime.Ticks - offset.Ticks;
            FuzzAssert.True(utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks, "InputDateTime<DateTimeOffset> rejects a date that is in range");
        }
    }

    /// <summary>
    /// Any date is displayed, and the text is read back as the same instant, truncated to the precision of the input. Blazor
    /// adds the seconds to a value that has none.
    /// </summary>
    [FuzzTarget("aspnetcore-components-inputdatetime-format", MaxLength = 16)]
    [FuzzSeedSource(nameof(GetInputDateTimeFormatSeeds))]
    internal static void InputDateTimeFormat(byte options, short offsetInMinutes, long value)
    {
        var offset = GetOffset(offsetInMinutes);
        var step = FuzzReader.Pick(Steps, options);
        var precision = step switch
        {
            "1" => TimeSpan.TicksPerSecond,
            "0.001" or "any" => 1,
            _ => TimeSpan.TicksPerMinute,
        };

        var ticks = (long)((ulong)value % (ulong)(DateTime.MaxValue.Ticks + 1));
        var dateTime = new DateTime(ticks, DateTimeKind.Unspecified);
        var text = AddSeconds(DateTimeInput<DateTime>.Format(dateTime, offset, step));
        FuzzAssert.True(DateTimeInput<DateTime>.TryParse(text, offset, out var parsedDateTime), "The displayed date is not valid");
        FuzzAssert.Equal(ticks - (ticks % precision), parsedDateTime.Ticks, "The displayed date is another date");

        var dateTimeOffset = new DateTimeOffset(ticks, TimeSpan.Zero);
        text = AddSeconds(DateTimeInput<DateTimeOffset>.Format(dateTimeOffset, offset, step));
        var displayedTicks = ticks + offset.Ticks;
        if (displayedTicks < 0 || displayedTicks > DateTime.MaxValue.Ticks)
            return; // The date cannot be displayed in the offset

        displayedTicks -= displayedTicks % precision;
        var parsed = DateTimeInput<DateTimeOffset>.TryParse(text, offset, out var parsedDateTimeOffset);
        FuzzAssert.Equal(displayedTicks - offset.Ticks >= 0, parsed, "The displayed date is not valid");
        if (parsed)
        {
            FuzzAssert.Equal(displayedTicks - offset.Ticks, parsedDateTimeOffset.UtcTicks, "The displayed date is another instant");
        }

        static string AddSeconds(string text) => text.Length is 16 ? text + ":00" : text;
    }

    /// <summary>
    /// Without an offset, the value is displayed in the local time zone. The text is read back as the same instant, even in the
    /// hour that is repeated at the end of the daylight saving time. A date and time that the user types is displayed back
    /// unchanged, or rejected when the clock skips it at the start of the daylight saving time.
    /// </summary>
    [FuzzTarget("aspnetcore-components-inputdatetime-timezone", MaxLength = 16)]
    [FuzzSeedSource(nameof(GetInputDateTimeTimeZoneSeeds))]
    internal static void InputDateTimeTimeZone(byte options, short offsetInMinutes, long value)
    {
        // The transitions are the ones of the United States
        var start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), month: 3, week: 2, DayOfWeek.Sunday);
        var end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), month: 11, week: 1, DayOfWeek.Sunday);
        var daylightDelta = FuzzReader.Pick(DaylightDeltas, options);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, daylightDelta, start, end);
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("Fuzz", TimeSpan.FromMinutes(offsetInMinutes % (12 * 60)), "Fuzz", "Fuzz", "Fuzz", [rule]);

        // The dates close to the limits cannot be displayed in every offset
        var ticks = TimeSpan.TicksPerDay + (long)((ulong)value % (ulong)(DateTime.MaxValue.Ticks - (2 * TimeSpan.TicksPerDay)));
        var dateTimeOffset = new DateTimeOffset(ticks, TimeSpan.Zero);
        FuzzAssert.True(DateTimeInput<DateTimeOffset>.TryRoundTrip(dateTimeOffset, timeZone, out var text, out var result), "The displayed date is not valid");
        FuzzAssert.Equal(dateTimeOffset.UtcDateTime, result.UtcDateTime, $"The displayed date '{text}' is another instant");

        // The same ticks, as the date and time that the user types
        var wallTime = new DateTime(ticks, DateTimeKind.Unspecified);
        var accepted = DateTimeInput<DateTimeOffset>.TryParseAndDisplay(wallTime, dateTimeOffset, timeZone, out text, out var displayedText);
        FuzzAssert.Equal(!IsSkippedTime(wallTime, daylightDelta), accepted, $"The input must reject only the skipped times: '{text}'");
        if (accepted)
        {
            FuzzAssert.Equal(text, displayedText, "The accepted date and time is displayed as another one");
        }
    }

    // The clock goes forward at 02:00 on the second Sunday of March
    private static bool IsSkippedTime(DateTime value, TimeSpan daylightDelta)
        => value is { Month: 3, DayOfWeek: DayOfWeek.Sunday, Day: >= 8 and <= 14 } && value.TimeOfDay >= TimeSpan.FromHours(2) && value.TimeOfDay < TimeSpan.FromHours(2) + daylightDelta;

    private static TimeSpan GetOffset(short offsetInMinutes) => TimeSpan.FromMinutes(offsetInMinutes % ((14 * 60) + 1));

    /// <summary>The parameters read from a query string, written to the URL, are read back as the same values.</summary>
    [FuzzTarget("aspnetcore-components-querystring")]
    [FuzzSeedSource(nameof(GetQueryStringSeeds))]
    [FuzzDictionary(nameof(QueryStringTokens))]
    internal static void QueryStringRoundTrip(bool useNavigationManager, string query)
    {
        if (!Uri.TryCreate("https://example.com/?" + query, UriKind.Absolute, out _))
            return;

        var component = ReadQueryString("https://example.com/?" + query);
        var navigationManager = new FuzzNavigationManager("https://example.com/?Texts=previous&other=1&Days=Monday");
        if (useNavigationManager)
        {
            navigationManager.UpdateUrlUsingParameters(component);
        }
        else
        {
            // The navigation completes synchronously, and does not use JavaScript
            var task = new QueryStringService(navigationManager, jsRuntime: null!).UpdateQueryString(component).AsTask();
            FuzzAssert.True(task.IsCompleted, "The update is not complete");
            task.GetAwaiter().GetResult();
        }

        var url = navigationManager.NavigatedTo ?? navigationManager.Uri;
        FuzzAssert.True(url.Contains("other=1", StringComparison.Ordinal), $"The other parameters are not kept: {url}");

        var result = ReadQueryString(url);
        AssertSameItems(component.Texts?.Select(ReplaceUnpairedSurrogates), result.Texts, url);
        AssertSameItems(component.Numbers, result.Numbers, url);
        AssertSameItems(component.Days, result.Days, url);
    }

    // An array without items has no parameter in the URL, so it is not read
    private static void AssertSameItems<T>(IEnumerable<T>? expected, IEnumerable<T>? actual, string url)
        => FuzzAssert.True((expected ?? []).SequenceEqual(actual ?? []), $"The items are different: {url}");

    // A URL cannot contain an unpaired surrogate
    private static string ReplaceUnpairedSurrogates(string value) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(value));

    private static ArrayComponent ReadQueryString(string url)
    {
        var component = new ArrayComponent();
        new QueryStringService(new FuzzNavigationManager(url), jsRuntime: null!).SetParametersFromQueryString(component);
        return component;
    }

    private static bool IsValidUri(string value)
    {
#if NET11_0_OR_GREATER
        return Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out _);
#else
        // On .NET 10, Uri.TryCreate throws when the host is made only of bidi control characters, and InputUrl<Uri>
        // rejects these values: https://github.com/dotnet/runtime/issues/1487, fixed in .NET 11.
        try
        {
            return Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out _);
        }
        catch (IndexOutOfRangeException)
        {
            return false;
        }
#endif
    }

    // The URL Standard removes the leading C0 controls and spaces, and the tabs and the line endings of the whole URL. The
    // scheme is then made of ASCII characters only, so "java\u017Fcript:" (a long s) is a relative URL.
    private static bool HasDangerousSchemeReference(string value)
    {
        var url = value.Replace("\t", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal).AsSpan();
        url = url.TrimStart(" \0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\b\v\f\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F");
        foreach (var scheme in DangerousSchemes)
        {
            if (url.Length >= scheme.Length && Ascii.EqualsIgnoreCase(url[..scheme.Length], scheme))
                return true;
        }

        return false;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInputUrlSeeds()
    {
        var index = 0;
        foreach (var value in GetTestStrings())
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"test-{index}"), value);
            index++;
        }

        yield return FuzzSeed.FromText("https", "https://example.com/");
        yield return FuzzSeed.FromText("javascript", "javascript:alert(1)");
        yield return FuzzSeed.FromText("javascript-tab", "java\tscript:alert(1)");
        yield return FuzzSeed.FromText("javascript-control", "\u0001javascript:alert(1)");
        yield return FuzzSeed.FromText("javascript-long-s", "java\u017Fcript:alert(1)");
        yield return FuzzSeed.FromText("data-newlines", "d\na\rt\ta:text/html,x");
        yield return FuzzSeed.FromText("relative", "/a/javascript:b");
        yield return FuzzSeed.FromText("empty", "");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInputDateTimeParseSeeds()
    {
        string[] values = ["2024-01-02T03:04", "2024-01-02T03:04:05", "2024-01-02T03:04:05.123", "2024-01-02T03:04:05.1234567", "0001-01-01T00:00", "9999-12-31T23:59:59.9999999", "2024-02-30T00:00", "2024-01-02", ""];
        foreach (var value in values)
        {
            yield return FuzzSeed.FromText($"{value}-utc", [0, 0], value);
            yield return FuzzSeed.FromText($"{value}-positive", [60, 0], value);
            yield return FuzzSeed.FromText($"{value}-negative", [0xC4, 0xFF], value);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInputDateTimeFormatSeeds()
    {
        long[] values = [0, 1, TimeSpan.TicksPerHour, new DateTime(2024, 1, 2, 3, 4, 5, 678, DateTimeKind.Unspecified).Ticks, DateTime.MaxValue.Ticks];
        for (byte step = 0; step < 5; step++)
        {
            foreach (var value in values)
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"{step}-{value}-positive"), [step, 60, 0, .. BitConverter.GetBytes(value)]);
                yield return (string.Create(CultureInfo.InvariantCulture, $"{step}-{value}-negative"), [step, 0xC4, 0xFF, .. BitConverter.GetBytes(value)]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInputDateTimeTimeZoneSeeds()
    {
        // The two transitions of 2024 in New York, and the hours around them
        DateTime[] transitions = [new(2024, 3, 10, 7, 0, 0), new(2024, 11, 3, 6, 0, 0)];
        foreach (var transition in transitions)
        {
            for (var minutes = -90; minutes <= 90; minutes += 30)
            {
                var ticks = transition.AddMinutes(minutes).Ticks - TimeSpan.TicksPerDay;
                yield return (string.Create(CultureInfo.InvariantCulture, $"month-{transition.Month}-{minutes}"), [0, .. BitConverter.GetBytes((short)-300), .. BitConverter.GetBytes(ticks)]);
            }
        }

        // The ticks are also a date and time that the user types: around the hour that is skipped, with each daylight delta
        for (byte delta = 0; delta < DaylightDeltas.Length; delta++)
        {
            foreach (var minutes in (int[])[119, 120, 149, 150, 179, 180, 239, 240])
            {
                var ticks = new DateTime(2024, 3, 10).AddMinutes(minutes).Ticks - TimeSpan.TicksPerDay;
                yield return (string.Create(CultureInfo.InvariantCulture, $"skipped-{delta}-{minutes}"), [delta, .. BitConverter.GetBytes((short)-300), .. BitConverter.GetBytes(ticks)]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetQueryStringSeeds()
    {
        string[] values = ["", "Texts=a&Texts=b%20c&Numbers=1&Numbers=-2&Days=Friday&Days=1", "Numbers=1&Numbers=a", "Texts=&Texts=%26", "texts=a&TEXTS=b", "Days=42", "Texts=%F0%9F%98%80&Texts=%00"];
        for (var i = 0; i < values.Length; i++)
        {
            yield return FuzzSeed.FromText($"{i}-service", [0], values[i]);
            yield return FuzzSeed.FromText($"{i}-navigation-manager", [1], values[i]);
        }
    }

    private static IEnumerable<string> GetTestStrings()
    {
        var source = FuzzResources.ReadText(typeof(ComponentsFuzzTargets).Assembly, "InputTests.cs");
        return StringRegex().Matches(source).Select(match => Regex.Unescape(match.Groups["value"].Value)).Distinct(StringComparer.Ordinal);
    }

    [GeneratedRegex("""(?<![$@"])"(?<value>(?:[^"\\\r\n]|\\.)*)"(?!")""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringRegex();

    // TryParseValueFromString is protected: the framework calls it when the bound value changes
    private sealed class UrlInput<TValue> : InputUrl<TValue>
    {
        public static bool TryParse(string value, out TValue? result)
        {
            using var input = new UrlInput<TValue>();
            return input.TryParseValueFromString(value, out result, out _);
        }
    }

    // The methods are protected: the framework calls them to display the value, and when the user changes it
    private sealed class DateTimeInput<TValue> : InputDateTime<TValue>
    {
        public static string Format(TValue value, TimeSpan offset, string step)
        {
            using var input = Create(offset, step);
            return input.FormatValueAsString(value);
        }

        public static bool TryParse(string value, TimeSpan offset, [MaybeNullWhen(false)] out TValue result)
        {
            using var input = Create(offset, step: "any");
            var success = input.TryParseValueFromString(value, out result, out var errorMessage);
            FuzzAssert.Equal(success, errorMessage is null, "The error message");
            return success;
        }

        // The input reads the text while it still has the value that it displays
        public static bool TryRoundTrip(TValue value, TimeZoneInfo timeZone, out string text, [MaybeNullWhen(false)] out TValue result)
        {
            using var input = new DateTimeInput<TValue>
            {
                LocalTimeZone = timeZone,
                Value = value,
                AdditionalAttributes = new Dictionary<string, object>(StringComparer.Ordinal) { ["step"] = "any" },
            };
            text = input.FormatValueAsString(value);
            return input.TryParseValueFromString(text, out result, out _);
        }

        // The user replaces the current value with another date and time, which the input then displays
        public static bool TryParseAndDisplay(DateTime value, TValue currentValue, TimeZoneInfo timeZone, out string text, out string? displayedText)
        {
            using var input = new DateTimeInput<TValue>
            {
                LocalTimeZone = timeZone,
                Value = currentValue,
                AdditionalAttributes = new Dictionary<string, object>(StringComparer.Ordinal) { ["step"] = "any" },
            };
            text = value.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
            var success = input.TryParseValueFromString(text, out var result, out var errorMessage);
            FuzzAssert.Equal(success, errorMessage is null, "The error message");
            displayedText = success ? input.FormatValueAsString(result) : null;
            return success;
        }

        private static DateTimeInput<TValue> Create(TimeSpan offset, string step) => new()
        {
            Offset = offset,
            DisplayName = "Date",
            AdditionalAttributes = new Dictionary<string, object>(StringComparer.Ordinal) { ["step"] = step },
        };
    }

    private sealed class FuzzNavigationManager : NavigationManager
    {
        public FuzzNavigationManager(string uri) => Initialize("https://example.com/", uri);

        public string? NavigatedTo { get; private set; }

        protected override void NavigateToCore(string uri, NavigationOptions options) => NavigatedTo = uri;
    }

    private sealed class ArrayComponent : ComponentBase
    {
        [Parameter, SupplyParameterFromQuery] public string[]? Texts { get; set; }

        [Parameter, SupplyParameterFromQuery] public int[]? Numbers { get; set; }

        [Parameter, SupplyParameterFromQuery] public DayOfWeek[]? Days { get; set; }
    }
}
