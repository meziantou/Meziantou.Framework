using Meziantou.AspNetCore.Components.Tests.TestComponents;
using Meziantou.AspNetCore.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Meziantou.AspNetCore.Components.Tests;

/// <summary>Posts the forms of an application that uses static server-side rendering only.</summary>
public sealed class StaticFormTests
{
    private static async Task<WebApplication> StartApplicationAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(StaticFormTests).Assembly.GetName().Name,
            EnvironmentName = Environments.Production,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning);
        builder.Services.AddRazorComponents();
        var app = builder.Build();
        app.UseAntiforgery();
        app.MapRazorComponents<StaticAppRoot>();
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    [Theory]
    [InlineData("/static-inputs")]
    [InlineData("/static-generic-form")]
    public async Task APostedFormGivesTheValuesBackToTheModel(string url)
    {
        await using var app = await StartApplicationAsync();
        await using var browser = WebAppBrowser.Create(app.GetTestServer(), new WebAppBrowserOptions { EnableJavaScript = false });
        var page = await browser.OpenAsync(url);

        // The form is posted without a change: the values of the model must not become the default ones
        await page.GetByRole("button", "Send").ClickAsync();
        await page.WaitForAssertionAsync(() => Assert.Equal("Ada|2024-01-02T03:04|Friday|Monday|3f2504e0-4f89-11d3-9a0c-0305e82c3301|https://example.com/a|01:30:00|True", page.Find("#result").TextContent));

        await page.Find<Meziantou.Framework.WebPlatform.Dom.HtmlInputElement>("[name='Model.Name']").FillAsync("Grace");
        await page.Find("[name='Model.Date']").FillAsync("2025-06-07T08:09");
        await page.Locator("[name='Model.Day']").SelectOptionAsync("Tuesday");
        await page.Locator("[name='Model.OptionalDay']").SelectOptionAsync("");
        await page.Find("[name='Model.Id']").FillAsync("00000000-0000-0000-0000-000000000001");
        await page.Find("[name='Model.Url']").FillAsync("https://example.com/b");
        await page.Find("[name='Model.Duration']").FillAsync("02:00:00");
        await page.GetByRole("button", "Send").ClickAsync();
        await page.WaitForAssertionAsync(() => Assert.Equal("Grace|2025-06-07T08:09|Tuesday||00000000-0000-0000-0000-000000000001|https://example.com/b|02:00:00|True", page.Find("#result").TextContent));
    }

    [Fact]
    public async Task TheNamesOfTheFieldsStartWithTheExpressionOfTheModel()
    {
        var html = await BlazorTestRenderer.RenderAsync<GenericFormNamesPage>();

        Assert.Equal(["contact.Name", "contacts[1].Name", "Name"], System.Text.RegularExpressions.Regex.Matches(html, "(?<= name=\")[^\"]*", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(10)).Select(match => match.Value));
    }
}
