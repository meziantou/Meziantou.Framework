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
}
