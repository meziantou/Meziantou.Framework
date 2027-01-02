using System.Linq.Expressions;
using System.Reflection;
using Meziantou.AspNetCore.Components.Tests.TestComponents;
using Meziantou.AspNetCore.Testing;
using Meziantou.AspNetCore.Testing.Components;
using Microsoft.AspNetCore.Components;

namespace Meziantou.AspNetCore.Components.Tests;

public sealed class InputTests
{
    private static Task<string> RenderInputAsync<TComponent, TValue>(TValue value, Expression<Func<TValue>> valueExpression)
        where TComponent : IComponent
        => BlazorTestRenderer.RenderAsync<TComponent>(
            ("Value", value),
            ("ValueExpression", valueExpression));

    private sealed class Holder
    {
        public Guid Id { get; set; }
        public DayOfWeek? Day { get; set; }
        public Uri? Url { get; set; }
        public string? Text { get; set; }
    }

    [Fact]
    public async Task InputGuidRendersATextInput()
    {
        // A GUID is not a URL, so type="url" made the browser mark every correctly filled field as invalid
        var holder = new Holder { Id = Guid.Empty };
        var html = await RenderInputAsync<InputGuid<Guid>, Guid>(holder.Id, () => holder.Id);

        Assert.Contains("type=\"text\"", html);
        Assert.DoesNotContain("type=\"url\"", html);
        Assert.Contains("value=\"00000000-0000-0000-0000-000000000000\"", html);
    }

    [Fact]
    public void InputGuidHasANonEmptyParsingErrorMessage()
    {
        // Formatting an empty message produced an empty validation error, so the field turned red with no explanation
        using var input = new InputGuid<Guid>();
        var message = input.ParsingErrorMessage;

        Assert.NotEmpty(message);
        Assert.Contains("{0}", message);
    }

    [Fact]
    public void InputUrlHasANonEmptyParsingErrorMessage()
    {
        using var input = new InputUrl<Uri>();
        var message = input.ParsingErrorMessage;

        Assert.NotEmpty(message);
        Assert.Contains("{0}", message);
    }

    [Fact]
    public async Task InputEnumSelectRendersAnEmptyOptionForNullableEnums()
    {
        var holder = new Holder();
        var html = await RenderInputAsync<InputEnumSelect<DayOfWeek?>, DayOfWeek?>(holder.Day, () => holder.Day);

        Assert.Contains("<option value=\"\">", html);
        Assert.Contains("<option value=\"Sunday\">Sunday</option>", html);
    }

    [Fact]
    public async Task InputEnumSelectHasNoEmptyOptionForNonNullableEnums()
    {
        var day = DayOfWeek.Monday;
        var html = await BlazorTestRenderer.RenderAsync<InputEnumSelect<DayOfWeek>>(
            ("Value", DayOfWeek.Monday),
            ("ValueExpression", (Expression<Func<DayOfWeek>>)(() => day)));

        Assert.DoesNotContain("<option value=\"\">", html);
        Assert.Equal(7, html.Split("<option", StringSplitOptions.None).Length - 1);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JavaScript:alert(1)")]
    [InlineData("  javascript:alert(1)")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("data:text/html;base64,PHNjcmlwdD4=")]
    [InlineData("java\tscript:alert(1)")]
    [InlineData("java\nscript:alert(1)")]
    [InlineData("java\rscript:alert(1)")]
    [InlineData("javascript\t:alert(1)")]
    [InlineData("\tjava\r\nscript:alert(1)")]
    [InlineData("\u0001javascript:alert(1)")]
    [InlineData("\0javascript:alert(1)")]
    [InlineData("\u001Fjavascript:alert(1)")]
    [InlineData("\u0001 \u0008vbscript:msgbox(1)")]
    [InlineData("d\ta\nt\ra:text/html,<script>alert(1)</script>")]
    public void InputUrlRejectsSchemesThatExecuteScript(string value)
    {
        Assert.False(TryParse<InputUrl<Uri>, Uri>(value, out _));
        Assert.False(TryParse<InputUrl<string>, string>(value, out _));
    }

    [Theory]
    [InlineData("https://example.com/")]
    [InlineData("http://example.com/a?b=c")]
    [InlineData("/relative/path")]
    public void InputUrlAcceptsOrdinaryUrls(string value)
    {
        Assert.True(TryParse<InputUrl<Uri>, Uri>(value, out var parsed));
        Assert.Equal(value, parsed?.ToString());
        Assert.True(TryParse<InputUrl<string>, string>(value, out var parsedString));
        Assert.Equal(value, parsedString);
    }

    [Theory]
    [InlineData("mailto:user@example.com")]
    [InlineData("relative/javascript:alert(1)")]
    [InlineData("?q=javascript:alert(1)")]
    [InlineData("#javascript:alert(1)")]
    [InlineData("/javascript:alert(1)")]
    [InlineData("javascript2:alert(1)")]
    public void InputUrlAcceptsUrlsWhoseSchemeDoesNotExecuteScript(string value)
    {
        Assert.True(TryParse<InputUrl<string>, string>(value, out var parsed));
        Assert.Equal(value, parsed);
    }

    [Theory]
    [InlineData("\\\\\u202E")]
    [InlineData("\\\\\u200E\u200F")]
    [InlineData("\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\\u202E")]
    public void InputUrlAcceptsHostsMadeOfBidiControlCharactersAsUriDoes(string value)
    {
        var accepted = TryParse<InputUrl<Uri>, Uri>(value, out _);
#if NET11_0_OR_GREATER
        Assert.Equal(Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out _), accepted);
#else
        Assert.False(accepted);
#endif
        Assert.True(TryParse<InputUrl<string>, string>(value, out var parsed));
        Assert.Equal(value, parsed);
    }

    // TryParseValueFromString is protected, so reach it the way the framework does
    private static bool TryParse<TComponent, TValue>(string value, out TValue? result)
        where TComponent : IDisposable, new()
    {
        using var component = new TComponent();
        var method = typeof(TComponent).GetMethod("TryParseValueFromString", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var args = new object?[] { value, null, null };
        var success = (bool)method.Invoke(component, args)!;
        result = success ? (TValue?)args[1] : default;
        return success;
    }

    [Fact]
    public async Task Interactive_InputEnumSelectBindsTheSelectedValue()
    {
        await using var host = new ComponentTestHost();
        var page = await host.RenderAsync<InputsPage>();
        var select = page.GetByLabel("Day");
        Assert.Equal(["(none)", "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"], select.Locator("option").GetElements().Select(option => option.TextContent));
        Assert.Equal("Monday", select.InputValue);

        await select.SelectOptionAsync("Friday");
        Assert.Equal(DayOfWeek.Friday, page.Instance.Day);

        await select.SelectOptionAsync("");
        Assert.Null(page.Instance.Day);
    }

    [Fact]
    public async Task Interactive_InputGuidReportsInvalidValues()
    {
        await using var host = new ComponentTestHost();
        var page = await host.RenderAsync<InputsPage>();
        var input = page.GetByLabel("Identifier");

        await input.FillAsync("not a guid");
        Assert.Equal(["The Id field must be a valid GUID."], GetValidationMessages(page));
        Assert.Equal("invalid", input.GetAttribute("class")?.Split(' ').Last());
        Assert.Equal(Guid.Empty, page.Instance.Id);

        var id = Guid.NewGuid();
        await input.FillAsync(id.ToString());
        Assert.Equal(id, page.Instance.Id);
        Assert.Empty(GetValidationMessages(page));
    }

    [Fact]
    public async Task Interactive_InputUrlRejectsScriptUrls()
    {
        await using var host = new ComponentTestHost();
        var page = await host.RenderAsync<InputsPage>();
        var input = page.GetByLabel("Website");

        await input.FillAsync("javascript:alert(1)");
        Assert.Null(page.Instance.Url);
        Assert.Equal(["The Url field must be a valid URL."], GetValidationMessages(page));

        await input.FillAsync("https://example.com/path");
        Assert.Equal(new Uri("https://example.com/path"), page.Instance.Url);
        Assert.Empty(GetValidationMessages(page));
    }

    // Since .NET 11, ValidationMessage also renders an empty message element when the field is valid
    private static string?[] GetValidationMessages<TComponent>(RenderedComponent<TComponent> component)
        where TComponent : IComponent
        => [.. component.FindAll(".validation-message").Select(message => message.TextContent).Where(text => !string.IsNullOrEmpty(text))];

    private enum LocalizedLevel
    {
        [System.ComponentModel.DataAnnotations.Display(Name = nameof(GenericFormTests.LocalizedLabels.Name), ResourceType = typeof(GenericFormTests.LocalizedLabels))]
        Low,

        [System.ComponentModel.DataAnnotations.Display(Order = 1)]
        High,
    }

    [Fact]
    public async Task InputEnumSelectTranslatesTheOptionsForEachRender()
    {
        var level = LocalizedLevel.Low;
        var previousUICulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = GenericFormTests.LocalizedLabels.French;
            var html = await RenderInputAsync<InputEnumSelect<LocalizedLevel>, LocalizedLevel>(level, () => level);
            Assert.Contains(">Nom</option>", html);

            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            html = await RenderInputAsync<InputEnumSelect<LocalizedLevel>, LocalizedLevel>(level, () => level);
            Assert.Contains(">Name</option>", html);

            // An attribute without a name does not hide the name of the member
            Assert.Contains("<option value=\"High\">High</option>", html);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUICulture;
        }
    }

    private enum LevelWithAliases
    {
        None = 0,
        One = 1,
        Default = One,
    }

    [Fact]
    public async Task InputEnumSelectRendersOneOptionPerValue()
    {
        var level = LevelWithAliases.One;
        var html = await RenderInputAsync<InputEnumSelect<LevelWithAliases>, LevelWithAliases>(level, () => level);

        Assert.Equal(2, html.Split("<option", StringSplitOptions.None).Length - 1);
        Assert.Contains($"<option value=\"{level}\" selected", html);
    }

    private sealed class DateTimeInput<TValue> : InputDateTime<TValue>
    {
        public static DateTimeInput<TValue> Create(TimeSpan? offset = null, object? step = null) => new()
        {
            Offset = offset,
            AdditionalAttributes = step is null ? null : new Dictionary<string, object>(StringComparer.Ordinal) { ["step"] = step },
        };

        public static DateTimeInput<TValue> Create(TimeZoneInfo timeZone, TValue? value, TimeSpan? offset = null) => new() { LocalTimeZone = timeZone, Value = value, Offset = offset };

        public string Format(TValue? value) => FormatValueAsString(value);

        public bool TryParse(string? value, out TValue? result, out string? errorMessage) => TryParseValueFromString(value, out result, out errorMessage);

        public void SetParameters() => OnParametersSet();
    }

    // The rule of New York: the clock goes forward from 02:00 to 03:00 on the second Sunday of March, and goes back from
    // 02:00 to 01:00 on the first Sunday of November
    private static TimeZoneInfo CreateDaylightSavingTimeZone()
    {
        var start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), month: 3, week: 2, DayOfWeek.Sunday);
        var end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), month: 11, week: 1, DayOfWeek.Sunday);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), start, end);
        return TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.FromHours(-5), "Test", "Test", "Test", [rule]);
    }

    [Theory]
    [InlineData("2025-05-05T05:06", "2025-05-05T05:06:00.0000000")]
    [InlineData("2025-05-05T05:06:00", "2025-05-05T05:06:00.0000000")] // Blazor adds the seconds
    [InlineData("2025-05-05T05:06:07", "2025-05-05T05:06:07.0000000")]
    [InlineData("2025-05-05T05:06:07.25", "2025-05-05T05:06:07.2500000")]
    public void InputDateTimeReadsTheValuesOfTheBrowsers(string text, string expected)
    {
        using var input = DateTimeInput<DateTime>.Create();
        Assert.True(input.TryParse(text, out var date, out var errorMessage));
        Assert.Equal(expected, date.ToString("O", CultureInfo.InvariantCulture));
        Assert.Null(errorMessage);

        using var instantInput = DateTimeInput<DateTimeOffset?>.Create(TimeSpan.FromHours(2));
        Assert.True(instantInput.TryParse(text, out var instant, out _));
        Assert.Equal(expected + "+02:00", instant!.Value.ToString("O", CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("2025-05-05")]
    [InlineData("2025-13-05T05:05:00")]
    [InlineData("05/05/2025 05:05")]
    public void InputDateTimeRejectsInvalidValues(string? text)
    {
        using var input = DateTimeInput<DateTime>.Create();
        Assert.False(input.TryParse(text, out _, out var errorMessage));
        Assert.Contains("must be a date and time", errorMessage);
    }

    [Theory]
    [InlineData("0001-01-01T00:00", 2)]
    [InlineData("9999-12-31T23:00", -2)]
    public void InputDateTimeRejectsTheInstantsOutOfRange(string text, int offset)
    {
        using var input = DateTimeInput<DateTimeOffset>.Create(TimeSpan.FromHours(offset));
        Assert.False(input.TryParse(text, out _, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(120)]
    [InlineData(-570)]
    [InlineData(840)]
    public void InputDateTimeDisplaysTheTextThatGivesTheSameInstant(int? offsetInMinutes)
    {
        using var input = DateTimeInput<DateTimeOffset>.Create(offsetInMinutes is null ? null : TimeSpan.FromMinutes(offsetInMinutes.Value));
        foreach (var valueOffset in new[] { 0, 5, -8 })
        {
            foreach (var month in new[] { 1, 7 })
            {
                var value = new DateTimeOffset(2024, month, 15, 12, 34, 0, TimeSpan.FromHours(valueOffset));
                Assert.True(input.TryParse(input.Format(value.AddSeconds(42)), out var result, out _));
                Assert.Equal(value.UtcDateTime, result.UtcDateTime);
            }
        }
    }

    [Theory]
    [InlineData("2024-11-03T05:30Z", "2024-11-03T01:30", "2024-11-03T01:31", "2024-11-03T01:31-04:00")]
    [InlineData("2024-11-03T06:30Z", "2024-11-03T01:30", "2024-11-03T01:31", "2024-11-03T01:31-05:00")]
    [InlineData("2024-11-03T04:30Z", "2024-11-03T00:30", "2024-11-03T01:30", "2024-11-03T01:30-04:00")]
    [InlineData("2024-11-03T05:30Z", "2024-11-03T01:30", "2024-11-03T02:30", "2024-11-03T02:30-05:00")]
    [InlineData("2024-07-01T12:00Z", "2024-07-01T08:00", "2024-12-01T08:00", "2024-12-01T08:00-05:00")]
    [InlineData(null, "", "2024-11-03T01:30", "2024-11-03T01:30-05:00")]
    public void InputDateTimeKeepsTheOffsetOfTheRepeatedHour(string? value, string displayed, string text, string expected)
    {
        DateTimeOffset? currentValue = value is null ? null : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
        using var input = DateTimeInput<DateTimeOffset?>.Create(CreateDaylightSavingTimeZone(), currentValue);
        Assert.Equal(displayed, input.Format(currentValue));
        Assert.True(input.TryParse(text, out var result, out _));
        Assert.Equal(expected, result!.Value.ToString("yyyy-MM-ddTHH:mmzzz", CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("2024-03-10T01:59", "2024-03-10T01:59-05:00")]
    [InlineData("2024-03-10T02:00", null)]
    [InlineData("2024-03-10T02:30", null)]
    [InlineData("2024-03-10T02:59:59.9999999", null)]
    [InlineData("2024-03-10T03:00", "2024-03-10T03:00-04:00")]
    public void InputDateTimeRejectsTheSkippedHour(string text, string? expected)
    {
        var timeZone = CreateDaylightSavingTimeZone();
        using var input = DateTimeInput<DateTimeOffset>.Create(timeZone, value: default);
        Assert.Equal(expected is not null, input.TryParse(text, out var result, out var errorMessage));
        if (expected is null)
        {
            Assert.Contains("must be a date and time", errorMessage);
        }
        else
        {
            Assert.Equal(expected, result.ToString("yyyy-MM-ddTHH:mmzzz", CultureInfo.InvariantCulture));
            Assert.Equal(text, input.Format(result));
        }

        // A DateTime has no offset, so every date and time is valid
        using var dateTimeInput = DateTimeInput<DateTime>.Create(timeZone, value: default);
        Assert.True(dateTimeInput.TryParse(text, out var dateTime, out _));
        Assert.Equal(DateTime.Parse(text, CultureInfo.InvariantCulture), dateTime);
    }

    [Fact]
    public void InputDateTimeAcceptsTheSkippedHourWithAnOffset()
    {
        using var input = DateTimeInput<DateTimeOffset>.Create(CreateDaylightSavingTimeZone(), value: default, TimeSpan.FromHours(2));
        Assert.True(input.TryParse("2024-03-10T02:30", out var result, out _));
        Assert.Equal("2024-03-10T02:30+02:00", result.ToString("yyyy-MM-ddTHH:mmzzz", CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(15 * 60 * 60)]
    [InlineData(-15 * 60 * 60)]
    [InlineData((14 * 60 * 60) + 60)]
    [InlineData((-14 * 60 * 60) - 60)]
    [InlineData(30)]
    [InlineData(-30)]
    [InlineData(0.5)]
    public void InputDateTimeRejectsInvalidOffsets(double offsetInSeconds)
    {
        var offset = TimeSpan.FromSeconds(offsetInSeconds);
        using var input = DateTimeInput<DateTimeOffset>.Create(offset);
        Assert.Throws<ArgumentOutOfRangeException>("Offset", () => input.SetParameters());

        using var nullableInput = DateTimeInput<DateTimeOffset?>.Create(offset);
        Assert.Throws<ArgumentOutOfRangeException>("Offset", () => nullableInput.SetParameters());

        // The offset has no effect on a DateTime
        using var dateTimeInput = DateTimeInput<DateTime>.Create(offset);
        dateTimeInput.SetParameters();
        Assert.True(dateTimeInput.TryParse("2025-05-05T05:06", out var dateTime, out _));
        Assert.Equal(new DateTime(2025, 5, 5, 5, 6, 0), dateTime);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-14 * 60)]
    [InlineData(-570)]
    [InlineData(14 * 60)]
    public void InputDateTimeAcceptsValidOffsets(int? offsetInMinutes)
    {
        TimeSpan? offset = offsetInMinutes is null ? null : TimeSpan.FromMinutes(offsetInMinutes.Value);
        using var input = DateTimeInput<DateTimeOffset>.Create(offset);
        input.SetParameters();
        Assert.True(input.TryParse("2025-05-05T05:06", out var result, out _));
        Assert.Equal(new DateTime(2025, 5, 5, 5, 6, 0), result.DateTime);
        if (offset is not null)
        {
            Assert.Equal(offset.Value, result.Offset);
        }
    }

    [Theory]
    [InlineData(-12)]
    [InlineData(12)]
    public void InputDateTimeFormatsTheExtremeValues(int offset)
    {
        using var input = DateTimeInput<DateTimeOffset>.Create(TimeSpan.FromHours(offset));
        Assert.Equal(offset < 0 ? "0001-01-01T00:00" : "0001-01-01T12:00", input.Format(default));
        Assert.Equal(offset < 0 ? "9999-12-31T11:59" : "9999-12-31T23:59", input.Format(DateTimeOffset.MaxValue));
    }

    [Theory]
    [InlineData(null, "2024-01-02T03:04")]
    [InlineData("60", "2024-01-02T03:04")]
    [InlineData(3600, "2024-01-02T03:04")]
    [InlineData("invalid", "2024-01-02T03:04")]
    [InlineData("1", "2024-01-02T03:04:05")]
    [InlineData(1, "2024-01-02T03:04:05")]
    [InlineData("0.001", "2024-01-02T03:04:05.678")]
    [InlineData("any", "2024-01-02T03:04:05.678")]
    public void InputDateTimeDisplaysTheSecondsWithTheStepAttribute(object? step, string expected)
    {
        using var input = DateTimeInput<DateTime>.Create(step: step);
        Assert.Equal(expected, input.Format(new DateTime(2024, 1, 2, 3, 4, 5, 678)));
    }

    [Fact]
    public async Task Interactive_InputDateTimeUpdatesTheValues()
    {
        await using var host = new ComponentTestHost();
        var page = await host.RenderAsync<DateInputsPage>(parameters => parameters.Add(c => c.Offset, TimeSpan.FromHours(2)));
        Assert.Equal("2024-01-01T10:00", page.GetByLabel("Date", exact: true).InputValue);
        Assert.Equal("2024-06-01T14:00", page.GetByLabel("Instant", exact: true).InputValue);
        Assert.Equal("2024-01-01T10:00:07", page.GetByLabel("Seconds").InputValue);

        await page.GetByLabel("Date", exact: true).FillAsync("2025-05-05T05:05");
        await page.GetByLabel("Nullable date").FillAsync("2025-05-06T05:05");
        await page.GetByLabel("Instant", exact: true).FillAsync("2024-06-01T14:30");
        await page.GetByLabel("Nullable instant").FillAsync("2025-05-07T05:05");
        await page.GetByLabel("Seconds").FillAsync("2025-05-05T05:05:09");

        Assert.Empty(GetValidationMessages(page));
        Assert.Equal(new DateTime(2025, 5, 5, 5, 5, 0), page.Instance.Date);
        Assert.Equal(new DateTime(2025, 5, 6, 5, 5, 0), page.Instance.NullableDate);
        Assert.Equal(new DateTimeOffset(2024, 6, 1, 12, 30, 0, TimeSpan.Zero), page.Instance.Instant);
        Assert.Equal(new DateTimeOffset(2025, 5, 7, 5, 5, 0, TimeSpan.FromHours(2)), page.Instance.NullableInstant);
        Assert.Equal(new DateTime(2025, 5, 5, 5, 5, 9), page.Instance.Seconds);

        await page.GetByLabel("Nullable date").ClearAsync();
        Assert.Null(page.Instance.NullableDate);

        await page.GetByLabel("Date", exact: true).ClearAsync();
        Assert.Equal(["The Date field must be a date and time."], GetValidationMessages(page));
    }
}
