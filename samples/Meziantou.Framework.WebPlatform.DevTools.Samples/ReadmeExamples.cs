using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.Playwright;

namespace Meziantou.Framework.WebPlatform.DevTools.Samples;

internal static class ReadmeExamples
{
    public static async Task AllowNetworkRequests()
    {
        #region DevToolsServer_AllowNetworkRequests
        await using var server = new DevToolsServer(new DevToolsServerOptions
        {
            DocumentLoader = DocumentLoader.Create(), // the pages can load any URL
        });
        await server.StartAsync();

        using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync(server.HttpEndpoint.ToString());
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("https://example.com/");
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync("Example Domain");
        await page.ScreenshotAsync(new() { Path = "example.png", FullPage = true });
        #endregion

        Console.WriteLine($"Screenshot saved to {Path.GetFullPath("example.png")}");
    }

    public static async Task ConnectToTheCommandLineTool()
    {
        #region DevToolsTool_Connect
        // The server runs in another process: Meziantou.Framework.WebPlatform.DevTools.Tool --allow-network
        using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync("http://127.0.0.1:9222/");
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("https://example.com/");
        #endregion
    }
}
