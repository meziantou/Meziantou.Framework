using System.Net.WebSockets;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Playwright;
using WebSocket = System.Net.WebSockets.WebSocket;

namespace Meziantou.Framework.WebPlatform.DevTools.Tests;

public sealed class DevToolsServerTests(DevToolsServerFixture fixture) : IClassFixture<DevToolsServerFixture>
{
    private static ILocatorAssertions Expect(ILocator locator) => Assertions.Expect(locator);

    private static IPageAssertions Expect(IPage page) => Assertions.Expect(page);

    [Fact]
    public async Task ReadmeExample_Connect()
    {
        // The test starts its own driver and server. Microsoft.Playwright does not notice when its driver exits, and then
        // waits forever: the timeout fails the test instead of hanging the test run.
        byte[] screenshot;
        try
        {
            screenshot = await RunExampleAsync().WaitAsync(TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException("The example did not complete within 2 minutes. " + DevToolsServerFixture.DescribeDrivers(), ex);
        }

        Assert.NotEmpty(screenshot);

        static async Task<byte[]> RunExampleAsync()
        {
            #region DevToolsServer_ConnectOverCDP
            await using var server = new DevToolsServer(); // no DocumentLoader: the pages use page.SetContentAsync() and the routes
            await server.StartAsync();

            using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.ConnectOverCDPAsync(server.HttpEndpoint.ToString());
            var context = await browser.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.SetContentAsync("""
                <label for=name>Name</label><input id=name>
                <button onclick="document.querySelector('output').textContent = 'Hello ' + document.querySelector('input').value">Greet</button>
                <output></output>
                """);

            await page.GetByLabel("Name").FillAsync("World");
            await page.GetByRole(AriaRole.Button, new() { Name = "Greet" }).ClickAsync();
            await Assertions.Expect(page.Locator("output")).ToHaveTextAsync("Hello World");
            var screenshot = await page.ScreenshotAsync();
            #endregion

            return screenshot;
        }
    }

    [Fact]
    public async Task SetContent_EvaluateAndTitle()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<title>Hello</title><p id=p>world</p>");

        Assert.Equal("Hello", await page.TitleAsync());
        Assert.Equal(42, await page.EvaluateAsync<int>("() => 40 + 2"));
        Assert.Equal("world", await page.EvaluateAsync<string>("(id) => document.getElementById(id).textContent", "p"));
    }

    [Fact]
    public async Task Evaluate_SerializesTheArgumentsAndTheResults()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;

        var result = await page.EvaluateAsync<Dictionary<string, object>>("(arg) => ({ sum: arg.values.reduce((a, b) => a + b, 0), name: arg.name.toUpperCase(), flag: !arg.flag, nothing: null })", new { values = new[] { 1, 2, 3 }, name = "abc", flag = false });
        var array = await page.EvaluateAsync<string[]>("() => ['a', 'b']");
        var date = await page.EvaluateAsync<DateTime>("() => new Date(Date.UTC(2020, 0, 2))");
        var promise = await page.EvaluateAsync<int>("async () => { await new Promise(r => setTimeout(r, 10)); return 5; }");

        Assert.Equal(6, Convert.ToInt32(result["sum"], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("ABC", result["name"]?.ToString());
        Assert.Equal(["a", "b"], array);
        Assert.Equal(new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc), date.ToUniversalTime());
        Assert.Equal(5, promise);
    }

    [Fact]
    public async Task Evaluate_ThrowsTheErrorsOfThePage()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;

        var exception = await Assert.ThrowsAsync<PlaywrightException>(() => page.EvaluateAsync("() => { throw new Error('boom'); }"));

        Assert.Contains("boom", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EvaluateHandle_JSHandleAndElementHandle()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<div id=a>text</div>");

        var handle = await page.EvaluateHandleAsync("() => ({ a: 1, b: 'two' })");
        var property = await handle.GetPropertyAsync("b");
        var element = await page.QuerySelectorAsync("#a");

        Assert.Equal("two", await property.JsonValueAsync<string>());
        Assert.Equal(1, await handle.EvaluateAsync<int>("(o) => o.a"));
        Assert.NotNull(element);
        Assert.Equal("text", await element.TextContentAsync());
        Assert.Equal("DIV", await element.EvaluateAsync<string>("(e) => e.tagName"));
        Assert.Equal("text", await page.EvalOnSelectorAsync<string>("#a", "(e) => e.textContent"));
        await handle.DisposeAsync();
    }

    [Fact]
    public async Task Goto_ReturnsTheResponseAndWaitsForTheLoadEvent()
    {
        var url = fixture.AddPage("goto.html", "<title>Goto</title><script>window.loaded = false; addEventListener('load', () => window.loaded = true);</script>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;

        var response = await page.GotoAsync(url);

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);
        Assert.True(response.Ok);
        Assert.Equal(url, page.Url);
        Assert.Equal("Goto", await page.TitleAsync());
        Assert.True(await page.EvaluateAsync<bool>("() => window.loaded"));
        Assert.Contains("<title>Goto</title>", await response.TextAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Goto_NotFound_ReturnsA404Response()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;

        var response = await page.GotoAsync("https://test.local/does-not-exist");

        Assert.NotNull(response);
        Assert.Equal(404, response.Status);
    }

    [Fact]
    public async Task Goto_NetworkError_Throws()
    {
        fixture.AddResource("network-error", _ => null);
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;

        var exception = await Assert.ThrowsAsync<PlaywrightException>(() => page.GotoAsync("https://test.local/network-error"));

        Assert.Contains("net::ERR_FAILED", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReloadAndHistory()
    {
        var first = fixture.AddPage("history-1.html", "<title>One</title><a href=history-2.html>next</a>");
        fixture.AddPage("history-2.html", "<title>Two</title>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.GotoAsync(first);

        await page.ClickAsync("a");
        await Expect(page).ToHaveTitleAsync("Two");
        await page.GoBackAsync();
        Assert.Equal("One", await page.TitleAsync());
        await page.GoForwardAsync();
        Assert.Equal("Two", await page.TitleAsync());
        await page.ReloadAsync();
        Assert.Equal("Two", await page.TitleAsync());
        await Expect(page).ToHaveURLAsync("https://test.local/history-2.html");
    }

    [Fact]
    public async Task Locators_FindTheElements()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("""
            <h1>Title</h1>
            <label for=name>Name</label><input id=name placeholder="Your name">
            <button>Submit</button><button disabled>Cancel</button>
            <img alt="Logo" src="data:image/gif;base64,R0lGODlhAQABAAAAACw=">
            <span title="Tooltip">hover</span>
            <ul><li>Apple</li><li>Banana</li><li>Cherry</li></ul>
            <div data-testid=status>Ready</div>
            """);

        Assert.Equal("Title", await page.GetByRole(AriaRole.Heading).TextContentAsync());
        Assert.Equal(2, await page.GetByRole(AriaRole.Button).CountAsync());
        Assert.True(await page.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).IsDisabledAsync());
        Assert.Equal("name", await page.GetByLabel("Name").GetAttributeAsync("id"));
        Assert.Equal("name", await page.GetByPlaceholder("Your name").GetAttributeAsync("id"));
        Assert.Equal("IMG", await page.GetByAltText("Logo").EvaluateAsync<string>("e => e.tagName"));
        Assert.Equal("hover", await page.GetByTitle("Tooltip").TextContentAsync());
        Assert.Equal("Ready", await page.GetByTestId("status").InnerTextAsync());
        Assert.Equal("Banana", await page.Locator("li").Nth(1).TextContentAsync());
        Assert.Equal("Cherry", await page.Locator("li").Last.TextContentAsync());
        Assert.Equal("Cherry", await page.Locator("li").Filter(new() { HasText = "err" }).TextContentAsync());
        Assert.Equal(["Apple", "Banana", "Cherry"], await page.Locator("ul > li").AllTextContentsAsync());
        Assert.Equal("Banana", await page.GetByText("Banana").TextContentAsync());
        Assert.Equal("Apple", await page.Locator("ul").Locator("li").First.TextContentAsync());
        Assert.Equal("Apple", await page.Locator("xpath=//li[1]").TextContentAsync());
    }

    [Fact]
    public async Task Locators_StrictModeViolation_Throws()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<button>A</button><button>B</button>");

        // The violation is reported as soon as the locator resolves: no short timeout (the first evaluation of a process parses
        // the injected scripts of Playwright, which takes seconds on a loaded CI machine)
        var exception = await Assert.ThrowsAsync<PlaywrightException>(() => page.GetByRole(AriaRole.Button).ClickAsync());

        Assert.Contains("strict mode violation", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Actions_ClickFillTypePressCheckSelect()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("""
            <button onclick="this.textContent = Number(this.textContent) + 1">0</button>
            <input id=text>
            <textarea id=area></textarea>
            <input id=check type=checkbox>
            <select id=select><option value=a>Alpha</option><option value=b>Beta</option></select>
            <div id=dbl ondblclick="this.textContent = 'double'">dbl</div>
            """);

        await page.Locator("button").ClickAsync();
        await page.Locator("button").ClickAsync();
        await page.Locator("#text").FillAsync("hello");
        await page.Locator("#area").PressSequentiallyAsync("abc");
        await page.Locator("#area").PressAsync("Backspace");
        await page.Locator("#check").CheckAsync();
        var selected = await page.Locator("#select").SelectOptionAsync("Beta");
        await page.Locator("#dbl").DblClickAsync();

        Assert.Equal("2", await page.Locator("button").TextContentAsync());
        Assert.Equal("hello", await page.Locator("#text").InputValueAsync());
        Assert.Equal("ab", await page.Locator("#area").InputValueAsync());
        Assert.True(await page.Locator("#check").IsCheckedAsync());
        Assert.Equal(["b"], selected);
        Assert.Equal("b", await page.Locator("#select").InputValueAsync());
        Assert.Equal("double", await page.Locator("#dbl").TextContentAsync());

        await page.Locator("#check").UncheckAsync();
        Assert.False(await page.Locator("#check").IsCheckedAsync());
    }

    [Fact]
    public async Task Actions_PressEnterSubmitsTheForm()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<form onsubmit=\"event.preventDefault(); document.title = 'submitted ' + this.q.value\"><input name=q></form>");

        await page.Locator("input").FillAsync("query");
        await page.Locator("input").PressAsync("Enter");

        await Expect(page).ToHaveTitleAsync("submitted query");
    }

    [Fact]
    public async Task Actions_WaitForTheElementToBeEnabled()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<button disabled onclick=\"document.title = 'clicked'\">Go</button><script>setTimeout(() => document.querySelector('button').disabled = false, 200);</script>");

        await page.GetByRole(AriaRole.Button, new() { Name = "Go" }).ClickAsync();

        Assert.Equal("clicked", await page.TitleAsync());
    }

    [Fact]
    public async Task Actions_HoverAndFocus()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<div id=a style='width: 100px; height: 100px' onmouseover=\"document.title = 'over'\"></div><input id=b onfocus=\"this.value = 'focused'\">");

        await page.Locator("#a").HoverAsync();
        await page.Locator("#b").FocusAsync();

        Assert.Equal("over", await page.TitleAsync());
        Assert.Equal("focused", await page.Locator("#b").InputValueAsync());
    }

    [Fact]
    public async Task Actions_SetInputFiles()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<input type=file onchange=\"document.title = this.files[0].name + ':' + this.files[0].size\">");

        await page.Locator("input").SetInputFilesAsync(new FilePayload { Name = "file.txt", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes("hello") });

        await Expect(page).ToHaveTitleAsync("file.txt:5");

        // Playwright reads the files of the client: the server does not need the access to the files (AllowFileAccess)
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(path, "content", TestContext.Current.CancellationToken);
        try
        {
            await page.Locator("input").SetInputFilesAsync(path);
            await Expect(page).ToHaveTitleAsync(Path.GetFileName(path) + ":7");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Keyboard_TypeAndShortcuts()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<input id=a autofocus>");
        await page.Locator("#a").FocusAsync();

        await page.Keyboard.TypeAsync("Hello");
        await page.Keyboard.PressAsync("Shift+A");
        await page.Keyboard.InsertTextAsync(" world");

        Assert.Equal("HelloA world", await page.Locator("#a").InputValueAsync());
    }

    [Fact]
    public async Task Mouse_ClickAtCoordinates()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<style>body { margin: 0 }</style><div style='width: 100px; height: 100px' onclick=\"document.title = event.clientX + ',' + event.clientY\"></div>");

        await page.Mouse.ClickAsync(10, 20);

        Assert.Equal("10,20", await page.TitleAsync());
    }

    [Fact]
    public async Task Assertions_PassAndFail()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<title>Assertions</title><p id=a>Hello world</p><p id=b hidden>Hidden</p><input id=c value=v><input id=d type=checkbox checked><ul><li>1</li><li>2</li></ul>");

        await Expect(page.Locator("#a")).ToHaveTextAsync("Hello world");
        await Expect(page.Locator("#a")).ToContainTextAsync("world");
        await Expect(page.Locator("#a")).ToBeVisibleAsync();
        await Expect(page.Locator("#b")).ToBeHiddenAsync();
        await Expect(page.Locator("#c")).ToHaveValueAsync("v");
        await Expect(page.Locator("#d")).ToBeCheckedAsync();
        await Expect(page.Locator("li")).ToHaveCountAsync(2);
        await Expect(page.Locator("li")).ToHaveTextAsync(["1", "2"]);
        await Expect(page.Locator("#a")).ToHaveAttributeAsync("id", "a");
        await Expect(page.Locator("#missing")).Not.ToBeVisibleAsync();
        await Expect(page).ToHaveTitleAsync("Assertions");

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => Expect(page.Locator("#a")).ToHaveTextAsync("Goodbye", new() { Timeout = 500 }));
        Assert.Contains("Goodbye", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Hello world", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Assertions_WaitForTheExpectedValue()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<p id=a>Loading</p><script>setTimeout(() => document.getElementById('a').textContent = 'Done', 300);</script>");

        await Expect(page.Locator("#a")).ToHaveTextAsync("Done");
    }

    [Fact]
    public async Task WaitForSelectorAndWaitForFunction()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<script>setTimeout(() => { const p = document.createElement('p'); p.id = 'late'; p.textContent = 'late'; document.body.append(p); window.ready = true; }, 200);</script>");

        var element = await page.WaitForSelectorAsync("#late");
        await page.WaitForFunctionAsync("() => window.ready === true");

        Assert.NotNull(element);
        Assert.Equal("late", await element.TextContentAsync());
    }

    [Fact]
    public async Task Screenshots()
    {
        var (context, page) = await fixture.NewPageAsync(new() { ViewportSize = new() { Width = 200, Height = 100 } });
        await using var _ = context;
        await page.SetContentAsync("<style>body { margin: 0; background: red } div { width: 50px; height: 20px; background: blue }</style><div></div>");

        var png = await page.ScreenshotAsync();
        var jpeg = await page.ScreenshotAsync(new() { Type = ScreenshotType.Jpeg });
        var element = await page.Locator("div").ScreenshotAsync();

        Assert.Equal((200, 100), GetPngSize(png));
        Assert.Equal((50, 20), GetPngSize(element));
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);

        static (int Width, int Height) GetPngSize(byte[] png) => (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
    }

    [Fact]
    public async Task Pdf()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<h1>PDF</h1>");

        var pdf = await page.PdfAsync(new() { Format = "A4" });

        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public async Task Dialogs_AreGivenToTheClient()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        var messages = new List<string>();
        page.Dialog += async (_, dialog) =>
        {
            messages.Add(dialog.Type + ":" + dialog.Message);
            await dialog.AcceptAsync(dialog.Type == "prompt" ? "answer" : null);
        };

        var result = await page.EvaluateAsync<string>("() => [confirm('sure?'), prompt('name?')].join()");

        Assert.Equal("true,answer", result);
        Assert.Equal(["confirm:sure?", "prompt:name?"], messages);
    }

    [Fact]
    public async Task Dialogs_WithoutHandler_AreDismissed()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;

        Assert.False(await page.EvaluateAsync<bool>("() => confirm('sure?')"));
    }

    [Fact]
    public async Task ConsoleMessagesAndPageErrors()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        var console = new List<string>();
        var pageError = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        page.Console += (_, message) => console.Add(message.Type + ":" + message.Text);
        page.PageError += (_, error) => pageError.TrySetResult(error);

        await page.SetContentAsync("<script>console.log('hello', 1); console.warn('careful'); setTimeout(() => { throw new Error('oops'); }, 0);</script>");

        // The error is thrown by a timer, after the console messages: they are received once the error is
        var error = await pageError.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Contains("log:hello 1", console);
        Assert.Contains("warning:careful", console);
        Assert.Contains("oops", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Popups()
    {
        var target = fixture.AddPage("popup-target.html", "<title>Popup</title>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync($"<a href='{target}' target=_blank>open</a>");

        var popup = await page.RunAndWaitForPopupAsync(() => page.ClickAsync("a"));
        await popup.WaitForLoadStateAsync();

        Assert.Equal("Popup", await popup.TitleAsync());
        Assert.Equal(2, context.Pages.Count);
    }

    [Fact]
    public async Task Popups_TheScriptsAndTheRoutesOfTheContextApplyToTheFirstDocument()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await context.AddInitScriptAsync("window.fromInitScript = 42;");
        await context.RouteAsync("**/routed-popup", route => route.FulfillAsync(new() { Body = "<script>document.title = String(window.fromInitScript);</script>", ContentType = "text/html" }));
        await page.SetContentAsync("<a href='https://test.local/routed-popup' target=_blank>open</a>");

        var popup = await page.RunAndWaitForPopupAsync(() => page.ClickAsync("a"));
        await popup.WaitForLoadStateAsync();

        Assert.Equal("42", await popup.TitleAsync());
    }

    [Fact]
    public async Task Popups_WithoutUrl()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;

        var popup = await page.RunAndWaitForPopupAsync(() => page.EvaluateAsync("() => { window.open(); }"));

        Assert.Equal("about:blank", popup.Url);
        Assert.Equal(2, await popup.EvaluateAsync<int>("() => 1 + 1"));
    }

    [Fact]
    public async Task Frames()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<iframe name=child srcdoc='<button onclick=\"this.textContent = 1\">inner</button>'></iframe>");
        await page.WaitForFunctionAsync("() => document.querySelector('iframe').contentDocument?.querySelector('button')");

        await page.FrameLocator("iframe").GetByRole(AriaRole.Button).ClickAsync();

        Assert.Equal(2, page.Frames.Count);
        Assert.Equal("1", await page.FrameLocator("iframe").Locator("button").TextContentAsync());
        Assert.NotNull(page.Frame("child"));
    }

    [Fact]
    public async Task Routes_FulfillAbortAndContinue()
    {
        fixture.AddResource("api/data", request => new DocumentResource("{\"value\":\"original\"}") { Headers = [new("Content-Type", "application/json"), new("X-Echo", request.Headers.FirstOrDefault(h => h.Key == "X-Test").Value ?? "")] });
        var page1 = fixture.AddPage("routes.html", "<title>Routes</title>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.GotoAsync(page1);

        await page.RouteAsync("**/api/fulfilled", route => route.FulfillAsync(new() { Status = 201, Body = "fulfilled", ContentType = "text/plain" }));
        await page.RouteAsync("**/api/aborted", route => route.AbortAsync());
        await page.RouteAsync("**/api/data", route => route.ContinueAsync(new() { Headers = new Dictionary<string, string>(route.Request.Headers) { ["X-Test"] = "added" } }));

        var fulfilled = await page.EvaluateAsync<string>("() => fetch('/api/fulfilled').then(r => r.status + ':' + r.statusText.length + ':' + r.headers.get('content-type')).then(s => s)");
        var fulfilledText = await page.EvaluateAsync<string>("() => fetch('/api/fulfilled').then(r => r.text())");
        var aborted = await page.EvaluateAsync<string>("() => fetch('/api/aborted').then(() => 'ok', e => 'failed')");
        var echoed = await page.EvaluateAsync<string>("() => fetch('/api/data').then(r => r.headers.get('X-Echo'))");

        Assert.StartsWith("201:", fulfilled, StringComparison.Ordinal);
        Assert.Equal("fulfilled", fulfilledText);
        Assert.Equal("failed", aborted);
        Assert.Equal("added", echoed);
    }

    [Fact]
    public async Task RequestAndResponseEvents()
    {
        fixture.AddResource("events/data.json", _ => new DocumentResource("{\"a\":1}") { Headers = [new("Content-Type", "application/json")] });
        var url = fixture.AddPage("events.html", "<title>Events</title>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        var requests = new List<string>();
        page.Request += (_, request) => requests.Add(request.Method + " " + request.Url);
        await page.GotoAsync(url);

        var response = await page.RunAndWaitForResponseAsync(() => page.EvaluateAsync("() => fetch('/events/data.json', { method: 'POST', body: 'payload' })"), "**/data.json");

        Assert.Contains("GET " + url, requests);
        Assert.Equal(200, response.Status);
        Assert.Equal("POST", response.Request.Method);
        Assert.Equal("payload", response.Request.PostData);
        Assert.Equal(1, (await response.JsonAsync())?.GetProperty("a").GetInt32());
    }

    [Fact]
    public async Task Cookies_AndStorageState()
    {
        // Playwright enumerates the keys of localStorage (Object.keys): a key named as a method of Storage (e.g. "key") is not enumerated
        var url = fixture.AddPage("cookies.html", "<script>document.cookie = 'fromPage=1'; localStorage.setItem('token', 'value');</script>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;

        await context.AddCookiesAsync([new Cookie { Name = "added", Value = "yes", Url = "https://test.local/" }]);
        await page.GotoAsync(url);
        var cookies = await context.CookiesAsync();
        var documentCookie = await page.EvaluateAsync<string>("() => document.cookie");
        var state = await context.StorageStateAsync();

        Assert.Contains(cookies, c => c.Name == "added" && c.Value == "yes");
        Assert.Contains(cookies, c => c.Name == "fromPage" && c.Value == "1");
        Assert.Contains("added=yes", documentCookie, StringComparison.Ordinal);
        Assert.Contains("\"token\"", state, StringComparison.Ordinal);

        await context.ClearCookiesAsync();
        Assert.Empty(await context.CookiesAsync());

        await using var restored = await fixture.Browser.NewContextAsync(new() { StorageState = state });
        var restoredPage = await restored.NewPageAsync();
        await restoredPage.GotoAsync(url);
        Assert.Equal("value", await restoredPage.EvaluateAsync<string>("() => localStorage.getItem('token')"));
    }

    [Fact]
    public async Task Emulation_ViewportMediaLocaleAndUserAgent()
    {
        var (context, page) = await fixture.NewPageAsync(new() { Locale = "fr-FR", UserAgent = "TestAgent/1.0", ViewportSize = new() { Width = 640, Height = 480 } });
        await using var _ = context;

        Assert.Equal(640, await page.EvaluateAsync<int>("() => innerWidth"));
        Assert.Equal("fr-FR", await page.EvaluateAsync<string>("() => navigator.language"));
        Assert.Equal("TestAgent/1.0", await page.EvaluateAsync<string>("() => navigator.userAgent"));

        await page.SetViewportSizeAsync(800, 600);
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });

        Assert.Equal(800, await page.EvaluateAsync<int>("() => innerWidth"));
        Assert.True(await page.EvaluateAsync<bool>("() => matchMedia('(prefers-color-scheme: dark)').matches"));
        Assert.Equal(800, page.ViewportSize?.Width);
    }

    [Fact]
    public async Task InitScriptsAndBindings()
    {
        var url = fixture.AddPage("init.html", "<script>document.title = String(window.injected);</script>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await context.AddInitScriptAsync("window.injected = 42;");
        await page.ExposeFunctionAsync("add", (int a, int b) => a + b);

        await page.GotoAsync(url);

        Assert.Equal("42", await page.TitleAsync());
        Assert.Equal(5, await page.EvaluateAsync<int>("() => window.add(2, 3)"));
    }

    [Fact]
    public async Task ExtraHttpHeaders()
    {
        var url = fixture.AddPage("headers.html", "<p>headers</p>");
        var (context, page) = await fixture.NewPageAsync(new() { ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Extra"] = "value" } });
        await using var _ = context;

        await page.GotoAsync(url);

        Assert.Contains(fixture.Requests, request => request.Url == url && request.Headers.Any(header => header.Key == "X-Extra" && header.Value == "value"));
    }

    [Fact]
    public async Task Server_DisposeAsync_ClosesTheConnectedClients()
    {
        var server = new DevToolsServer();
        await server.StartAsync(TestContext.Current.CancellationToken);
        using var client = new ClientWebSocket();
        await client.ConnectAsync(server.WebSocketEndpoint, TestContext.Current.CancellationToken);

        // The client is still connected: disposing the server closes its connection
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Server_JsonVersionEndpoint()
    {
        using var httpClient = new HttpClient();

        using var document = System.Text.Json.JsonDocument.Parse(await httpClient.GetStringAsync(new Uri(fixture.Server.HttpEndpoint, "json/version"), TestContext.Current.CancellationToken));

        Assert.Equal(fixture.Server.WebSocketEndpoint.ToString(), document.RootElement.GetProperty("webSocketDebuggerUrl").GetString());
        Assert.StartsWith("HeadlessChrome/", document.RootElement.GetProperty("Browser").GetString(), StringComparison.Ordinal);
        Assert.Equal("[]", await httpClient.GetStringAsync(new Uri(fixture.Server.HttpEndpoint, "json/list"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Server_RejectsTheHostsThatAreNotIPAddresses()
    {
        using var httpClient = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(fixture.Server.HttpEndpoint, "json/version"));
        request.Headers.Host = "attacker.example";

        using var response = await httpClient.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task Server_RejectsTheUnknownWebSocketPaths()
    {
        using var client = new ClientWebSocket();
        var uri = new UriBuilder(fixture.Server.WebSocketEndpoint) { Path = "/devtools/browser/unknown" }.Uri;

        await Assert.ThrowsAsync<WebSocketException>(() => client.ConnectAsync(uri, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Protocol_CommandsAndErrors()
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);

        var version = await client.SendAsync("""{"id":1,"method":"Browser.getVersion"}""");
        var unknown = await client.SendAsync("""{"id":2,"method":"Unknown.command"}""");
        var invalid = await client.SendAsync("""{"method":"Browser.getVersion"}""");
        var badSession = await client.SendAsync("""{"id":3,"method":"Runtime.evaluate","sessionId":"none"}""");

        Assert.StartsWith("HeadlessChrome/", version.GetProperty("result").GetProperty("product").GetString(), StringComparison.Ordinal);
        Assert.Equal(-32601, unknown.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32600, invalid.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(3, badSession.GetProperty("id").GetInt32());
        Assert.Equal("Session with given id not found.", badSession.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task Protocol_CommandsAreTraced()
    {
        var activities = new System.Collections.Concurrent.ConcurrentQueue<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "Meziantou.Framework.WebPlatform",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> options) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Enqueue,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        var methods = new System.Collections.Concurrent.ConcurrentQueue<object?>();
        using var meterListener = new System.Diagnostics.Metrics.MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Name == "meziantou.framework.web_platform.devtools.command.duration")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, state) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "webplatform.devtools.method")
                {
                    methods.Enqueue(tag.Value);
                }
            }
        });
        meterListener.Start();

        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var created = await client.SendAsync("""{"id":1,"method":"Target.createTarget","params":{"url":"about:blank"}}""");
        var targetId = created.GetProperty("result").GetProperty("targetId").GetString();
        var sessionId = (await client.SendAsync("{\"id\":2,\"method\":\"Target.attachToTarget\",\"params\":{\"targetId\":\"" + targetId + "\",\"flatten\":true}}")).GetProperty("result").GetProperty("sessionId").GetString();
        var unknownMethod = "Telemetry.unknown" + Guid.NewGuid().ToString("N");
        await client.SendAsync("{\"id\":3,\"method\":\"" + unknownMethod + "\"}");
        await client.SendAsync("{\"id\":4,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"document.body.getBoundingClientRect().width\",\"returnByValue\":true},\"sessionId\":\"" + sessionId + "\"}");

        var unknown = Assert.Single(activities, activity => Equals(activity.GetTagItem("webplatform.devtools.method"), unknownMethod));
        Assert.Equal("webplatform.devtools.command", unknown.OperationName);
        Assert.Equal(System.Diagnostics.ActivityStatusCode.Error, unknown.Status);
        Assert.Equal(false, unknown.GetTagItem("webplatform.devtools.target_session"));

        // The work of a command of a page (here the layout of the evaluated script) is part of the activity of the command
        var commands = activities.Where(activity => activity.DisplayName == "Runtime.evaluate").Select(activity => activity.SpanId).ToHashSet();
        Assert.Contains(activities, activity => activity.OperationName == "webplatform.layout" && commands.Contains(activity.ParentSpanId));

        // The metrics record the methods that do not exist as _OTHER (the clients choose the names)
        Assert.Contains("_OTHER", methods);
        Assert.DoesNotContain(unknownMethod, methods);
    }

    [Fact]
    public async Task Protocol_PerformanceMetrics()
    {
        var url = fixture.AddPage("performance-metrics.html", "<iframe srcdoc='<p>child</p>'></iframe><p id=p>Hello</p><script>var width = document.getElementById('p').getBoundingClientRect().width;</script>");
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var created = await client.SendAsync("""{"id":1,"method":"Target.createTarget","params":{"url":"about:blank"}}""");
        var targetId = created.GetProperty("result").GetProperty("targetId").GetString();
        var sessionId = (await client.SendAsync("{\"id\":2,\"method\":\"Target.attachToTarget\",\"params\":{\"targetId\":\"" + targetId + "\",\"flatten\":true}}")).GetProperty("result").GetProperty("sessionId").GetString();

        // Like Chromium, there are no metrics while the domain is not enabled
        var disabled = await client.SendAsync("{\"id\":3,\"method\":\"Performance.getMetrics\",\"sessionId\":\"" + sessionId + "\"}");
        Assert.Empty(disabled.GetProperty("result").GetProperty("metrics").EnumerateArray());

        await client.SendAsync("{\"id\":4,\"method\":\"Performance.enable\",\"sessionId\":\"" + sessionId + "\"}");
        await client.SendAsync("{\"id\":5,\"method\":\"Page.navigate\",\"params\":{\"url\":\"" + url + "\"},\"sessionId\":\"" + sessionId + "\"}");
        for (var i = 0; i < 100; i++)
        {
            var state = await client.SendAsync("{\"id\":6,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"location.pathname + ' ' + document.readyState\",\"returnByValue\":true},\"sessionId\":\"" + sessionId + "\"}");
            if (state.GetProperty("result").GetProperty("result").GetProperty("value").GetString() == "/performance-metrics.html complete")
                break;

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        var result = await client.SendAsync("{\"id\":7,\"method\":\"Performance.getMetrics\",\"sessionId\":\"" + sessionId + "\"}");
        var metrics = result.GetProperty("result").GetProperty("metrics").EnumerateArray().ToDictionary(metric => metric.GetProperty("name").GetString()!, metric => metric.GetProperty("value").GetDouble());
        Assert.Equal(["Timestamp", "Documents", "Frames", "Nodes", "LayoutCount", "LayoutDuration", "ScriptDuration", "TaskDuration"], metrics.Keys);
        Assert.Equal(2, metrics["Frames"]);
        Assert.Equal(2, metrics["Documents"]);
        Assert.True(metrics["Nodes"] > 5);
        Assert.True(metrics["LayoutCount"] > 0);
        Assert.True(metrics["LayoutDuration"] > 0);
        Assert.True(metrics["ScriptDuration"] > 0);
        Assert.True(metrics["TaskDuration"] > 0);

        await client.SendAsync("{\"id\":8,\"method\":\"Performance.disable\",\"sessionId\":\"" + sessionId + "\"}");
        var afterDisable = await client.SendAsync("{\"id\":9,\"method\":\"Performance.getMetrics\",\"sessionId\":\"" + sessionId + "\"}");
        Assert.Empty(afterDisable.GetProperty("result").GetProperty("metrics").EnumerateArray());
    }

    [Fact]
    public async Task Protocol_AttachToTargetWithoutAutoAttach()
    {
        // As Puppeteer: the targets are created, then attached (they run at once, nobody waits for them)
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);

        var created = await client.SendAsync("""{"id":1,"method":"Target.createTarget","params":{"url":"about:blank"}}""");
        var targetId = created.GetProperty("result").GetProperty("targetId").GetString();
        var attached = await client.SendAsync("{\"id\":2,\"method\":\"Target.attachToTarget\",\"params\":{\"targetId\":\"" + targetId + "\",\"flatten\":true}}");
        var sessionId = attached.GetProperty("result").GetProperty("sessionId").GetString();
        var evaluated = await client.SendAsync("{\"id\":3,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"[1, 2].map(x => x * 21)\",\"returnByValue\":true},\"sessionId\":\"" + sessionId + "\"}");
        var targets = await client.SendAsync("""{"id":4,"method":"Target.getTargets"}""");

        Assert.Equal("[21,42]", evaluated.GetProperty("result").GetProperty("result").GetProperty("value").GetRawText());
        Assert.Contains(targets.GetProperty("result").GetProperty("targetInfos").EnumerateArray(), target => target.GetProperty("targetId").GetString() == targetId && target.GetProperty("type").GetString() == "page");
    }

    [Fact]
    public async Task Protocol_LoneSurrogates()
    {
        // The strings of the pages can have lone surrogates: JSON.stringify writes them escaped, and the clients send them
        // escaped. The server reads them as JSON.parse does, and writes them as U+FFFD, as it does for any string.
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);

        var created = await client.SendAsync("""{"id":1,"method":"Target.createTarget","params":{"url":"about:blank"}}""");
        var targetId = created.GetProperty("result").GetProperty("targetId").GetString();
        var attached = await client.SendAsync("{\"id\":2,\"method\":\"Target.attachToTarget\",\"params\":{\"targetId\":\"" + targetId + "\",\"flatten\":true}}");
        var sessionId = attached.GetProperty("result").GetProperty("sessionId").GetString();
        var byValue = await client.SendAsync("{\"id\":3,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"[String.fromCharCode(0xDFFD), {[String.fromCharCode(0xD800)]: 1}]\",\"returnByValue\":true},\"sessionId\":\"" + sessionId + "\"}");
        var escapedExpression = await client.SendAsync("{\"id\":4,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"'\\uDFFD'.charCodeAt(0)\",\"returnByValue\":true},\"sessionId\":\"" + sessionId + "\"}");
        var unknownMethod = await client.SendAsync("""{"id":5,"method":"\uDFFD"}""");
        var unknownSession = await client.SendAsync("""{"id":6,"method":"Browser.getVersion","sessionId":"\uDFFD"}""");

        Assert.Equal("""["\uFFFD",{"\uFFFD":1}]""", byValue.GetProperty("result").GetProperty("result").GetProperty("value").GetRawText());
        Assert.Equal(0xDFFD, escapedExpression.GetProperty("result").GetProperty("result").GetProperty("value").GetInt32());
        Assert.Equal(-32601, unknownMethod.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("Session with given id not found.", unknownSession.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task Protocol_PausedTargetNavigatesOnceResumed()
    {
        // A command can create the browsing context of a paused target: the target still navigates to its URL when it is resumed
        var url = fixture.AddPage("paused.html", "<title>Paused</title>");
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        await client.SendAsync("""{"id":1,"method":"Target.setAutoAttach","params":{"autoAttach":true,"waitForDebuggerOnStart":true,"flatten":true}}""");

        await client.SendAsync("{\"id\":2,\"method\":\"Target.createTarget\",\"params\":{\"url\":\"" + url + "\"}}");
        var attached = client.Events.Single(e => e.GetProperty("method").GetString() == "Target.attachedToTarget").GetProperty("params");
        var sessionId = attached.GetProperty("sessionId").GetString();
        await client.SendAsync("{\"id\":3,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"1\"},\"sessionId\":\"" + sessionId + "\"}");
        await client.SendAsync("{\"id\":4,\"method\":\"Runtime.runIfWaitingForDebugger\",\"sessionId\":\"" + sessionId + "\"}");

        string? title = null;
        for (var i = 0; i < 100 && title != "Paused"; i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            var evaluated = await client.SendAsync("{\"id\":5,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"document.title\",\"returnByValue\":true},\"sessionId\":\"" + sessionId + "\"}");
            title = evaluated.GetProperty("result").GetProperty("result").TryGetProperty("value", out var value) ? value.GetString() : null;
        }

        Assert.Equal("Paused", title);
        Assert.True(attached.GetProperty("waitingForDebugger").GetBoolean());
    }

    [Fact]
    public async Task Protocol_PropertiesAreReleasedWithTheirGroup()
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var created = await client.SendAsync("""{"id":1,"method":"Target.createTarget","params":{"url":"about:blank"}}""");
        var targetId = created.GetProperty("result").GetProperty("targetId").GetString();
        var sessionId = (await client.SendAsync("{\"id\":2,\"method\":\"Target.attachToTarget\",\"params\":{\"targetId\":\"" + targetId + "\",\"flatten\":true}}")).GetProperty("result").GetProperty("sessionId").GetString();

        var evaluated = await client.SendAsync("{\"id\":3,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"({ inner: { a: 1 } })\",\"objectGroup\":\"inspection\"},\"sessionId\":\"" + sessionId + "\"}");
        var objectId = evaluated.GetProperty("result").GetProperty("result").GetProperty("objectId").GetString();
        var properties = await client.SendAsync("{\"id\":4,\"method\":\"Runtime.getProperties\",\"params\":{\"objectId\":\"" + objectId + "\",\"ownProperties\":true},\"sessionId\":\"" + sessionId + "\"}");
        var innerId = properties.GetProperty("result").GetProperty("result").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "inner").GetProperty("value").GetProperty("objectId").GetString();
        await client.SendAsync("{\"id\":5,\"method\":\"Runtime.releaseObjectGroup\",\"params\":{\"objectGroup\":\"inspection\"},\"sessionId\":\"" + sessionId + "\"}");
        var released = await client.SendAsync("{\"id\":6,\"method\":\"Runtime.getProperties\",\"params\":{\"objectId\":\"" + innerId + "\"},\"sessionId\":\"" + sessionId + "\"}");

        Assert.Equal("Could not find object with given id", released.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task Protocol_NavigationOfThePageAfterAFragmentNavigationIsReported()
    {
        var url = fixture.AddPage("fragment.html", "<p>fragment</p>");
        var next = fixture.AddPage("fragment-next.html", "<p>next</p>");
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var created = await client.SendAsync("""{"id":1,"method":"Target.createTarget","params":{"url":"about:blank"}}""");
        var targetId = created.GetProperty("result").GetProperty("targetId").GetString();
        var sessionId = (await client.SendAsync("{\"id\":2,\"method\":\"Target.attachToTarget\",\"params\":{\"targetId\":\"" + targetId + "\",\"flatten\":true}}")).GetProperty("result").GetProperty("sessionId").GetString();
        await client.SendAsync("{\"id\":3,\"method\":\"Page.enable\",\"sessionId\":\"" + sessionId + "\"}");

        await client.SendAsync("{\"id\":4,\"method\":\"Page.navigate\",\"params\":{\"url\":\"" + url + "\"},\"sessionId\":\"" + sessionId + "\"}");
        await client.SendAsync("{\"id\":5,\"method\":\"Page.navigate\",\"params\":{\"url\":\"" + url + "#section\"},\"sessionId\":\"" + sessionId + "\"}");
        await client.SendAsync("{\"id\":6,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"location.href = '" + next + "'\"},\"sessionId\":\"" + sessionId + "\"}");
        for (var i = 0; i < 100 && !client.Events.Exists(IsRequested); i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            await client.SendAsync("{\"id\":7,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"1\"},\"sessionId\":\"" + sessionId + "\"}");
        }

        Assert.Contains(client.Events, IsRequested);

        bool IsRequested(System.Text.Json.JsonElement e) => e.GetProperty("method").GetString() == "Page.frameRequestedNavigation" && e.GetProperty("params").GetProperty("url").GetString() == next;
    }

    [Fact]
    public async Task Cookies_HostOnlyCookiesKeepTheirScope()
    {
        var (context, _) = await fixture.NewPageAsync();
        await using var __ = context;

        // Playwright restores the saved cookies with a domain and a path: a domain without leading dot is a host-only cookie
        await context.AddCookiesAsync(
        [
            new Cookie { Name = "__Host-id", Value = "1", Domain = "test.local", Path = "/", Secure = true },
            new Cookie { Name = "host", Value = "2", Domain = "test.local", Path = "/" },
            new Cookie { Name = "domain", Value = "3", Domain = ".test.local", Path = "/" },
        ]);
        var cookies = await context.CookiesAsync();

        Assert.Equal("test.local", cookies.Single(c => c.Name == "__Host-id").Domain);
        Assert.Equal("test.local", cookies.Single(c => c.Name == "host").Domain);
        Assert.Equal(".test.local", cookies.Single(c => c.Name == "domain").Domain);
    }

    [Fact]
    public async Task Protocol_FetchInterception_DisabledInterceptionContinuesTheRequests()
    {
        using var parameters = System.Text.Json.JsonDocument.Parse("{}");
        var interception = new Network.FetchInterception(parameters.RootElement);
        var (_, pausedBefore) = interception.Pause();

        interception.Dispose();
        var (_, pausedAfter) = interception.Pause();

        Assert.IsType<Network.FetchDecision.Continue>(await pausedBefore.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.IsType<Network.FetchDecision.Continue>(await pausedAfter.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Protocol_SetFileInputFiles_InfersTheTypeOfTheFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "image.PNG");
        await File.WriteAllBytesAsync(path, [1, 2, 3], TestContext.Current.CancellationToken);
        try
        {
            await using var server = new DevToolsServer(new DevToolsServerOptions { AllowFileAccess = true });
            await server.StartAsync(TestContext.Current.CancellationToken);
            using var client = await CdpClient.ConnectAsync(server.WebSocketEndpoint);
            var created = await client.SendAsync("""{"id":1,"method":"Target.createTarget","params":{"url":"about:blank"}}""");
            var targetId = created.GetProperty("result").GetProperty("targetId").GetString();
            var sessionId = (await client.SendAsync("{\"id\":2,\"method\":\"Target.attachToTarget\",\"params\":{\"targetId\":\"" + targetId + "\",\"flatten\":true}}")).GetProperty("result").GetProperty("sessionId").GetString();
            var input = await client.SendAsync("{\"id\":3,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"document.body.appendChild(Object.assign(document.createElement('input'), { type: 'file' }))\"},\"sessionId\":\"" + sessionId + "\"}");
            var objectId = input.GetProperty("result").GetProperty("result").GetProperty("objectId").GetString();

            await client.SendAsync("{\"id\":4,\"method\":\"DOM.setFileInputFiles\",\"params\":{\"files\":[" + System.Text.Json.JsonSerializer.Serialize(path) + "],\"objectId\":\"" + objectId + "\"},\"sessionId\":\"" + sessionId + "\"}");
            var file = await client.SendAsync("{\"id\":5,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"(f => [f.name, f.type, f.size])(document.querySelector('input').files[0])\",\"returnByValue\":true},\"sessionId\":\"" + sessionId + "\"}");

            Assert.Equal("""["image.PNG","image/png",3]""", file.GetProperty("result").GetProperty("result").GetProperty("value").GetRawText());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Protocol_DispatchDragEvent_DropsFilesFromTheDisk()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "folder"));
        var path = Path.Combine(directory, "notes.txt");
        await File.WriteAllTextAsync(path, "hello", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(directory, "folder", "a.txt"), "a", TestContext.Current.CancellationToken);
        try
        {
            await using var server = new DevToolsServer(new DevToolsServerOptions { AllowFileAccess = true });
            await server.StartAsync(TestContext.Current.CancellationToken);
            using var client = await CdpClient.ConnectAsync(server.WebSocketEndpoint);
            var created = await client.SendAsync("""{"id":1,"method":"Target.createTarget","params":{"url":"about:blank"}}""");
            var targetId = created.GetProperty("result").GetProperty("targetId").GetString();
            var sessionId = (await client.SendAsync("{\"id\":2,\"method\":\"Target.attachToTarget\",\"params\":{\"targetId\":\"" + targetId + "\",\"flatten\":true}}")).GetProperty("result").GetProperty("sessionId").GetString();
            const string Setup = "document.body.style.margin = '0'; const zone = document.body.appendChild(Object.assign(document.createElement('div'), { style: 'height: 100px' })); window.log = [];" +
                "zone.ondragenter = e => log.push(e.type + ':' + e.isTrusted); zone.ondragover = e => e.preventDefault();" +
                "zone.ondrop = e => { e.preventDefault(); log.push(e.type + ':' + e.dataTransfer.effectAllowed + ':' + e.dataTransfer.getData('text/plain') + ':' + [...e.dataTransfer.items].filter(i => i.kind === 'file').map(i => i.webkitGetAsEntry().fullPath).join()); }";
            await client.SendAsync("{\"id\":3,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":" + System.Text.Json.JsonSerializer.Serialize(Setup) + "},\"sessionId\":\"" + sessionId + "\"}");

            var data = "{\"items\":[{\"mimeType\":\"text/plain\",\"data\":\"text\"}],\"files\":" + System.Text.Json.JsonSerializer.Serialize(new[] { path, Path.Combine(directory, "folder") }) + ",\"dragOperationsMask\":1}";
            await client.SendAsync("{\"id\":4,\"method\":\"Input.dispatchDragEvent\",\"params\":{\"type\":\"dragEnter\",\"x\":10,\"y\":10,\"data\":" + data + "},\"sessionId\":\"" + sessionId + "\"}");
            await client.SendAsync("{\"id\":5,\"method\":\"Input.dispatchDragEvent\",\"params\":{\"type\":\"drop\",\"x\":10,\"y\":20,\"data\":" + data + "},\"sessionId\":\"" + sessionId + "\"}");
            var log = await client.SendAsync("{\"id\":6,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"log.join('|')\",\"returnByValue\":true},\"sessionId\":\"" + sessionId + "\"}");

            Assert.Equal("dragenter:true|drop:copy:text:/notes.txt,/folder", log.GetProperty("result").GetProperty("result").GetProperty("value").GetString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ReadmeExample_HostInAspNetCore()
    {
        // The application listens on a Unix socket: the test does not have to find a free port
        var socketPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")[..12] + ".sock");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        // Kestrel expects a slash after "unix:". On Windows, the path starts with the drive letter: without the additional slash,
        // Kestrel listens on the port 80 instead of the socket.
        var url = "http://unix:" + (OperatingSystem.IsWindows() ? "/" : "") + socketPath;
        var application = RunExampleAsync(["--urls", url], stop.Token);
        try
        {
            for (var i = 0; i < 600 && !File.Exists(socketPath) && !application.IsCompleted; i++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }

            using (var client = await ConnectAsync(origin: null))
            {
                var version = await client.CallAsync(sessionId: null, "Browser.getVersion");
                Assert.StartsWith("HeadlessChrome/", version.GetProperty("result").GetProperty("product").GetString(), StringComparison.Ordinal);
            }

            // The connections of the web pages: another site, the site of the application itself (a DNS rebinding attack), and
            // a page without origin (a sandboxed frame, a file)
            foreach (var origin in (string[])["https://evil.example", "http://devtools.example", "null"])
            {
                var exception = await Assert.ThrowsAsync<WebSocketException>(() => ConnectAsync(origin));
                Assert.Contains("403", exception.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            await stop.CancelAsync();
            await application.WaitAsync(TimeSpan.FromMinutes(1), CancellationToken.None);
        }

        async Task<CdpClient> ConnectAsync(string? origin)
        {
            using var handler = new SocketsHttpHandler
            {
                ConnectCallback = async (_, cancellationToken) =>
                {
                    var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
                    await socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath), cancellationToken);
                    return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                },
            };
            using var invoker = new HttpMessageInvoker(handler);
#pragma warning disable CA2000 // The returned client disposes it
            var webSocket = new ClientWebSocket();
#pragma warning restore CA2000
            if (origin is not null)
            {
                webSocket.Options.SetRequestHeader("Origin", origin);
            }

            await webSocket.ConnectAsync(new Uri("ws://devtools.example/devtools"), invoker, TestContext.Current.CancellationToken);
            return new CdpClient(webSocket);
        }

        static async Task RunExampleAsync(string[] args, CancellationToken cancellationToken)
        {
            #region DevToolsServer_AspNetCore
            var builder = WebApplication.CreateBuilder(args);
            var app = builder.Build();
            await using var server = new DevToolsServer(new DevToolsServerOptions { DocumentLoader = DocumentLoader.Create() });

            // The clients connect to the WebSocket endpoint: playwright.Chromium.ConnectOverCDPAsync("ws://host/devtools")
            app.UseWebSockets();
            app.Map("/devtools", async context =>
            {
                if (!context.WebSockets.IsWebSocketRequest)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                // The browsers send the Origin header with the connections of the web pages, the automation clients do not.
                // Without this check, any web page opened on a machine that can reach the application could use the server.
                if (context.Request.Headers.ContainsKey("Origin"))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
                await server.HandleConnectionAsync(webSocket, context.RequestAborted);
            });

            await app.RunAsync(cancellationToken);
            #endregion
        }
    }

    [Fact]
    public async Task Protocol_FilesOfTheServer_AreNotReadByDefault()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(path, "secret", TestContext.Current.CancellationToken);
        try
        {
            using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
            var sessionId = await client.AttachToNewPageAsync();
            var input = await client.CallAsync(sessionId, "Runtime.evaluate", """{"expression":"document.body.appendChild(Object.assign(document.createElement('input'), { type: 'file' }))"}""");
            var objectId = input.GetProperty("result").GetProperty("result").GetProperty("objectId").GetString();

            var files = "[" + CdpClient.ToJson(path) + "]";
            var setFiles = await client.CallAsync(sessionId, "DOM.setFileInputFiles", "{\"files\":" + files + ",\"objectId\":\"" + objectId + "\"}");
            var drag = await client.CallAsync(sessionId, "Input.dispatchDragEvent", "{\"type\":\"drop\",\"x\":10,\"y\":10,\"data\":{\"items\":[],\"files\":" + files + ",\"dragOperationsMask\":1}}");

            Assert.StartsWith("Not allowed", setFiles.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.StartsWith("Not allowed", drag.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.Equal(0, (await client.EvaluateAsync(sessionId, "document.querySelector('input').files.length")).GetInt32());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("click 1, dblclick is not fired", """[["mousePressed",{"clickCount":1}],["mouseReleased",{"clickCount":1}]]""", "mousedown 1,mouseup 1,click 1")]
    [InlineData("a press with the count 2 is a double click", """[["mousePressed",{"clickCount":2}],["mouseReleased",{"clickCount":2}]]""", "mousedown 2,mouseup 2,click 2,dblclick 2")]
    [InlineData("the press counts the clicks", """[["mousePressed",{"clickCount":1}],["mouseReleased",{"clickCount":2}]]""", "mousedown 1,mouseup 1,click 1")]
    [InlineData("the count is not guessed from the time", """[["mousePressed",{"clickCount":1}],["mouseReleased",{"clickCount":1}],["mousePressed",{"clickCount":1}],["mouseReleased",{"clickCount":1}]]""", "mousedown 1,mouseup 1,click 1,mousedown 1,mouseup 1,click 1")]
    [InlineData("no count, no click", """[["mousePressed",{}],["mouseReleased",{}]]""", "mousedown 0,mouseup 0")]
    [InlineData("the modifiers are the ones of the event", """[["mousePressed",{"clickCount":1,"modifiers":8}],["mouseReleased",{"clickCount":1,"modifiers":8}],["mousePressed",{"clickCount":1}],["mouseReleased",{"clickCount":1}]]""", "mousedown 1 shift,mouseup 1 shift,click 1 shift,mousedown 1,mouseup 1,click 1")]
    public async Task Protocol_DispatchMouseEvent_ClickCountAndModifiers(string description, string events, string expected)
    {
        Assert.NotEmpty(description);
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.EvaluateAsync(sessionId, "window.log = []; for (const type of ['mousedown', 'mouseup', 'click', 'dblclick']) document.addEventListener(type, e => log.push(type + ' ' + e.detail + (e.shiftKey ? ' shift' : '')));");

        using var document = System.Text.Json.JsonDocument.Parse(events);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var parameters = System.Text.Json.Nodes.JsonNode.Parse(item[1].GetRawText())!.AsObject();
            parameters["type"] = item[0].GetString();
            parameters["x"] = 10;
            parameters["y"] = 10;
            parameters["button"] = "left";
            var response = await client.CallAsync(sessionId, "Input.dispatchMouseEvent", parameters.ToJsonString());
            Assert.True(response.TryGetProperty("result", out _), response.GetRawText());
        }

        Assert.Equal(expected, (await client.EvaluateAsync(sessionId, "log.join()")).GetString());
    }

    [Theory]
    [InlineData("""[{"type":"rawKeyDown","key":"a","code":"KeyA","windowsVirtualKeyCode":65},{"type":"char","key":"a","code":"KeyA","text":"a"},{"type":"keyUp","key":"a","code":"KeyA","windowsVirtualKeyCode":65}]""", "keydown,keypress 97,input a,keyup")]
    [InlineData("""[{"type":"keyDown","key":"a","code":"KeyA","windowsVirtualKeyCode":65,"text":"a"},{"type":"keyUp","key":"a","code":"KeyA","windowsVirtualKeyCode":65}]""", "keydown,keypress 97,input a,keyup")]
    [InlineData("""[{"type":"rawKeyDown","key":"Enter","code":"Enter","windowsVirtualKeyCode":13},{"type":"char","key":"Enter","code":"Enter","text":"\r"},{"type":"keyUp","key":"Enter","code":"Enter","windowsVirtualKeyCode":13}]""", "keydown,keypress 13,submit,keyup")]
    [InlineData("""[{"type":"keyDown","key":"Enter","code":"Enter","windowsVirtualKeyCode":13,"text":"\r"},{"type":"keyUp","key":"Enter","code":"Enter","windowsVirtualKeyCode":13}]""", "keydown,keypress 13,submit,keyup")]
    [InlineData("""[{"type":"keyDown","key":"Enter","code":"Enter","windowsVirtualKeyCode":13},{"type":"keyUp","key":"Enter","code":"Enter","windowsVirtualKeyCode":13}]""", "keydown,keyup")]
    public async Task Protocol_DispatchKeyEvent_Events(string events, string expected)
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.EvaluateAsync(sessionId, """
            document.body.innerHTML = '<form><input></form>';
            window.log = [];
            const input = document.querySelector('input');
            input.focus();
            for (const type of ['keydown', 'keyup']) input.addEventListener(type, e => log.push(type));
            input.addEventListener('keypress', e => log.push('keypress ' + e.charCode));
            input.addEventListener('input', e => log.push('input ' + e.data));
            document.querySelector('form').addEventListener('submit', e => { e.preventDefault(); log.push('submit'); });
            """);

        using var document = System.Text.Json.JsonDocument.Parse(events);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var response = await client.CallAsync(sessionId, "Input.dispatchKeyEvent", item.GetRawText());
            Assert.True(response.TryGetProperty("result", out _), response.GetRawText());
        }

        Assert.Equal(expected, (await client.EvaluateAsync(sessionId, "log.join()")).GetString());
    }

    [Theory]
    [InlineData("DOM.getDocument")]
    [InlineData("DOM.describeNode")]
    public async Task Protocol_DescribeNode_DeepDocument(string method)
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.EvaluateAsync(sessionId, "let parent; function clear() { document.body.textContent = ''; parent = document.body; } function nest(count) { for (let i = 0; i < count; i++) { const child = document.createElement('div'); parent.append(child); parent = child; } }");
        var root = await client.CallAsync(sessionId, "Runtime.evaluate", """{"expression":"document.documentElement"}""");
        var parameters = method == "DOM.getDocument" ? """{"depth":-1}""" : "{\"depth\":-1,\"objectId\":\"" + root.GetProperty("result").GetProperty("result").GetProperty("objectId").GetString() + "\"}";

        await NestAsync(200);
        var described = await client.CallAsync(sessionId, method, parameters);
        var node = described.GetProperty("result").GetProperty(method == "DOM.getDocument" ? "root" : "node");
        var depth = 0;
        while (node.TryGetProperty("children", out var children) && children.GetArrayLength() > 0)
        {
            node = children[children.GetArrayLength() - 1];
            depth++;
        }

        Assert.True(depth >= 200, "Depth: " + depth);

        foreach (var count in (int[])[500, 100_000])
        {
            await NestAsync(count);
            var error = (await client.CallAsync(sessionId, method, parameters)).GetProperty("error");
            Assert.Equal(-32000, error.GetProperty("code").GetInt32());
            Assert.StartsWith("Failed to convert response to JSON", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        }

        // The depth of the command limits the description: the server continues to run
        var shallow = await client.CallAsync(sessionId, method, parameters.Replace("-1", "3", StringComparison.Ordinal));
        Assert.True(shallow.TryGetProperty("result", out _), shallow.GetRawText());

        // Each evaluation has its own time limit: a single one that creates all the elements can exceed it on a slow machine
        async Task NestAsync(int count)
        {
            const int BatchSize = 5000;
            await client.EvaluateAsync(sessionId, "clear()");
            for (var remaining = count; remaining > 0; remaining -= BatchSize)
            {
                await client.EvaluateAsync(sessionId, "nest(" + Math.Min(remaining, BatchSize) + ")");
            }

            Assert.Equal(count, (await client.EvaluateAsync(sessionId, "document.body.getElementsByTagName('div').length")).GetInt32());
        }
    }

    [Fact]
    public async Task Protocol_ReturnByValue_NestedValues()
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();

        var value = await client.EvaluateAsync(sessionId, "function nest(count) { let value = 1; for (let i = 0; i < count; i++) value = [value]; return value; } nest(200)");
        var depth = 0;
        while (value.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            value = value[0];
            depth++;
        }

        Assert.Equal(200, depth);

        // A value that is too deep is an error of the command, and the page still answers
        foreach (var count in (string[])["995", "3000"])
        {
            var tooDeep = await client.CallAsync(sessionId, "Runtime.evaluate", "{\"returnByValue\":true,\"expression\":\"nest(" + count + ")\"}");
            Assert.Equal("Object reference chain is too long", tooDeep.GetProperty("error").GetProperty("message").GetString());
        }

        Assert.Equal(1, (await client.EvaluateAsync(sessionId, "1")).GetInt32());
    }

    [Fact]
    public async Task Protocol_ResponseThatCannotBeWritten_IsAnErrorOfTheCommand()
    {
        var (client, connection, run) = await CreateConnectionAsync(new DevToolsServerOptions());
        using (client)
        using (connection)
        {
            System.Text.Json.Nodes.JsonNode value = new System.Text.Json.Nodes.JsonObject();
            for (var i = 0; i < 2000; i++)
            {
                value = new System.Text.Json.Nodes.JsonArray(value);
            }

            Assert.True(Protocol.CdpMessage.TryParse("""{"id":12,"method":"Test.deep"}"""u8.ToArray(), out var message, out _, out _, out _));
            connection.Complete(message, new System.Text.Json.Nodes.JsonObject { ["value"] = value });

            var response = await client.ReceiveResponseAsync(12);
            Assert.StartsWith("Failed to convert response to JSON", response.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
            await client.CloseOutputAsync();
            await run.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Protocol_ClientThatDoesNotReadItsMessages_IsDisconnected()
    {
        using var sent = new SemaphoreSlim(0);
        var server = new DevToolsServer(new DevToolsServerOptions { DocumentLoader = new CallbackLoader(_ => sent.Release()), MaxConnections = 1 });
        await server.StartAsync(TestContext.Current.CancellationToken);
        using var first = await CreateBlockedClientAsync();
        await first.CloseOutputAsync();

        // The slot of the first client is released, even if it never reads its messages
        using var second = await CreateBlockedClientAsync();
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        // The client reads nothing after the response is queued: it is larger than the buffers of the sockets
        async Task<CdpClient> CreateBlockedClientAsync()
        {
            var client = await CdpClient.ConnectAsync(server.WebSocketEndpoint);
            var sessionId = await client.AttachToNewPageAsync();
            await client.PostAsync(sessionId, "Runtime.evaluate", """{"returnByValue":true,"expression":"'x'.repeat(50_000_000)"}""");
            await client.PostAsync(sessionId, "Runtime.evaluate", """{"expression":"setTimeout(() => fetch('https://test.local/sent'), 500)"}""");
            Assert.True(await sent.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
            return client;
        }
    }

    [Theory]
    [InlineData("Target.closeTarget")]
    [InlineData("Target.disposeBrowserContext")]
    [InlineData("Target.detachFromTarget")]
    [InlineData("Page.close")]
    [InlineData("Page.disable")]
    public async Task Protocol_OpenDialog_DoesNotBlockTheEndOfThePage(string method)
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var contextId = (await client.CallAsync(sessionId: null, "Target.createBrowserContext")).GetProperty("result").GetProperty("browserContextId").GetString()!;
        var (targetId, sessionId) = await client.CreatePageAsync(contextId);
        await client.CallAsync(sessionId, "Page.enable");
        await client.PostAsync(sessionId, "Runtime.evaluate", """{"expression":"alert('x'); confirm('y')"}""");
        await client.WaitForEventAsync("Page.javascriptDialogOpening");

        await AssertEndsAsync(client, method, targetId, sessionId, contextId);
    }

    [Theory]
    [InlineData("Target.closeTarget")]
    [InlineData("Target.disposeBrowserContext")]
    [InlineData("Target.detachFromTarget")]
    [InlineData("Fetch.disable")]
    public async Task Protocol_PausedSynchronousRequest_DoesNotBlockTheEndOfThePage(string method)
    {
        var url = fixture.AddPage("sync-paused.html", "<p>sync</p>");
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var contextId = (await client.CallAsync(sessionId: null, "Target.createBrowserContext")).GetProperty("result").GetProperty("browserContextId").GetString()!;
        var (targetId, sessionId) = await client.CreatePageAsync(contextId);
        await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"" + url + "\"}");
        await client.CallAsync(sessionId, "Fetch.enable");
        await client.PostAsync(sessionId, "Runtime.evaluate", """{"expression":"var x = new XMLHttpRequest(); x.open('GET', '/sync-paused.html', false); x.send(); x.status"}""");
        await client.WaitForEventAsync("Fetch.requestPaused");

        await AssertEndsAsync(client, method, targetId, sessionId, contextId);
    }

    [Theory]
    [InlineData("Target.closeTarget", "addEventListener('pagehide', () => navigator.sendBeacon('https://test.local/log', 'bye'))", false)]
    [InlineData("Target.closeTarget", "addEventListener('pagehide', () => navigator.sendBeacon('https://test.local/log', 'bye'))", true)]
    [InlineData("Page.close", "addEventListener('pagehide', () => navigator.sendBeacon('https://test.local/log', 'bye'))", false)]
    [InlineData("Target.closeTarget", "fetch('https://test.local/log', { method: 'POST', mode: 'no-cors', keepalive: true, body: 'bye' })", true)]
    [InlineData("Page.close", "fetch('https://test.local/log', { method: 'POST', mode: 'no-cors', keepalive: true, body: 'bye' })", true)]
    public async Task Protocol_ClosedPage_SendsItsKeepaliveRequests(string method, string script, bool isPaused)
    {
        var loader = new KeepaliveLoader();
        await using var server = new DevToolsServer(new DevToolsServerOptions { DocumentLoader = loader });
        await server.StartAsync(TestContext.Current.CancellationToken);
        using var client = await CdpClient.ConnectAsync(server.WebSocketEndpoint);
        var contextId = (await client.CallAsync(sessionId: null, "Target.createBrowserContext")).GetProperty("result").GetProperty("browserContextId").GetString()!;
        var (targetId, sessionId) = await client.CreatePageAsync(contextId);
        await client.CallAsync(sessionId, "Page.navigate", """{"url":"https://test.local/page"}""");
        if (isPaused)
        {
            // The client never answers
            await client.CallAsync(sessionId, "Fetch.enable");
        }

        await client.CallAsync(sessionId, "Runtime.evaluate", "{\"expression\":\"" + script + "; 0\"}");
        if (isPaused && script.StartsWith("fetch", StringComparison.Ordinal))
        {
            await client.WaitForEventAsync("Fetch.requestPaused");
        }

        await AssertEndsAsync(client, method, targetId, sessionId, contextId);

        var cancellationToken = await loader.Sent.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.False(cancellationToken.IsCancellationRequested);
        loader.Response.SetResult();
    }

    /// <summary>A loader that records the cancellation token of the request of <c>/log</c>, whose response arrives later.</summary>
    private sealed class KeepaliveLoader : DocumentLoader
    {
        private readonly TaskCompletionSource<CancellationToken> _sent = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<CancellationToken> Sent => _sent.Task;

        public TaskCompletionSource Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            if (request.Url == "https://test.local/log")
            {
                _sent.TrySetResult(cancellationToken);
                await Response.Task;
            }

            return new DocumentResource("<p>page</p>") { Headers = [new("Content-Type", "text/html")] };
        }
    }

    [Theory]
    [InlineData("""{"name":"é","url":"https://test.local/"}""", "b")]
    [InlineData("""{"name":"é","path":"/ü"}""", "b")]
    [InlineData("""{"name":"é","path":"/u"}""", "é,b")]
    [InlineData("""{"name":"b"}""", "é")]
    public async Task Protocol_DeleteCookies(string parameters, string expected)
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var contextId = (await client.CallAsync(sessionId: null, "Target.createBrowserContext")).GetProperty("result").GetProperty("browserContextId").GetString()!;
        var (_, sessionId) = await client.CreatePageAsync(contextId);
        var path = parameters.Contains("url", StringComparison.Ordinal) ? "/" : "/ü";
        await client.CallAsync(sessionId, "Network.setCookie", "{\"name\":\"é\",\"value\":\"1\",\"url\":\"https://test.local/\",\"path\":\"" + path + "\"}");
        await client.CallAsync(sessionId, "Network.setCookie", """{"name":"b","value":"2","url":"https://test.local/"}""");

        await client.CallAsync(sessionId, "Network.deleteCookies", parameters);

        var cookies = (await client.CallAsync(sessionId, "Storage.getCookies")).GetProperty("result").GetProperty("cookies").EnumerateArray().Select(cookie => cookie.GetProperty("name").GetString());
        Assert.Equal(expected.Split(',').Order(StringComparer.Ordinal), cookies.Order(StringComparer.Ordinal));
    }

    private static async Task AssertEndsAsync(CdpClient client, string method, string targetId, string sessionId, string contextId)
    {
        var isPageCommand = method is "Fetch.disable" or "Page.disable" or "Page.close";
        var parameters = method switch
        {
            "Target.closeTarget" => "{\"targetId\":\"" + targetId + "\"}",
            "Target.disposeBrowserContext" => "{\"browserContextId\":\"" + contextId + "\"}",
            "Target.detachFromTarget" => "{\"sessionId\":\"" + sessionId + "\"}",
            _ => "{}",
        };
        var response = await client.CallAsync(isPageCommand ? sessionId : null, method, parameters);
        Assert.True(response.TryGetProperty("result", out _), response.GetRawText());

        // The thread of the context runs the other pages again
        if (method is not "Target.disposeBrowserContext")
        {
            var other = await client.AttachToNewPageAsync(contextId);
            Assert.Equal(3, (await client.EvaluateAsync(other, "1 + 2")).GetInt32());
        }

        if (isPageCommand && method is not "Page.close")
        {
            Assert.Equal(4, (await client.EvaluateAsync(sessionId, "2 + 2")).GetInt32());
        }
    }

    [Theory]
    [InlineData("""{"expression":"alert('x')"}""", "Page.javascriptDialogOpening")]
    [InlineData("""{"expression":"var x = new XMLHttpRequest(); x.open('GET', 'https://test.local/sync', false); x.send()"}""", "Fetch.requestPaused")]
    public async Task Protocol_Disconnection_StopsTheThreadOfABlockedPage(string evaluate, string blocked)
    {
        var (client, connection, run) = await CreateConnectionAsync(new DevToolsServerOptions { DocumentLoader = new CallbackLoader(_ => { }) });
        Engine.EngineThread engine;
        using (connection)
        {
            using (client)
            {
                var sessionId = await client.AttachToNewPageAsync();
                await client.CallAsync(sessionId, "Page.enable");
                await client.CallAsync(sessionId, "Fetch.enable");
                engine = connection.Browser.GetTargets().Single().Context.Engine;
                await client.PostAsync(sessionId, "Runtime.evaluate", evaluate);
                await client.WaitForEventAsync(blocked);
                Assert.True(engine.IsAlive);
            }

            await run.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        }

        for (var i = 0; i < 600 && engine.IsAlive; i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.False(engine.IsAlive);
    }

    /// <summary>Runs a connection of the protocol over a connected pair of WebSockets, to observe its state.</summary>
    private static async Task<(CdpClient Client, Protocol.CdpConnection Connection, Task Run)> CreateConnectionAsync(DevToolsServerOptions options)
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
#pragma warning disable CA2000 // The caller disposes the client (and its socket) and the connection
        var clientSocket = new System.Net.Sockets.TcpClient();
        var accept = listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        await clientSocket.ConnectAsync((System.Net.IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
        var serverSocket = await accept;
        var client = new CdpClient(WebSocket.CreateFromStream(clientSocket.GetStream(), new WebSocketCreationOptions { IsServer = false }));
        var connection = new Protocol.CdpConnection(options);
#pragma warning restore CA2000
        return (client, connection, RunAsync());

        async Task RunAsync()
        {
            using (serverSocket)
            using (var webSocket = WebSocket.CreateFromStream(serverSocket.GetStream(), new WebSocketCreationOptions { IsServer = true }))
            {
                await connection.RunAsync(webSocket, TestContext.Current.CancellationToken);
            }
        }
    }

    /// <summary>A loader that calls a function for each request, and returns an empty response.</summary>
    private sealed class CallbackLoader(Action<DocumentRequest> callback) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            callback(request);
            return ValueTask.FromResult<DocumentResource?>(new DocumentResource("") { Headers = [new("Access-Control-Allow-Origin", "*")] });
        }
    }

    /// <summary>A loader that never answers.</summary>
    private sealed class HangingLoader(string hangingUrl) : DocumentLoader
    {
        public override async ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            if (request.Url == hangingUrl)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return new DocumentResource("<title>Other</title>") { Headers = [new("Content-Type", "text/html")] };
        }
    }

    [Theory]
    [InlineData("Page.navigate", """{"url":"https://test.local/other"}""")]
    [InlineData("Page.navigate", """{"url":"about:blank#fragment"}""")]
    [InlineData("Page.stopLoading", "{}")]
    public async Task Protocol_Navigate_ReplacedOrStoppedNavigationIsAborted(string method, string parameters)
    {
        await using var server = new DevToolsServer(new DevToolsServerOptions { DocumentLoader = new HangingLoader("https://test.local/hang") });
        await server.StartAsync(TestContext.Current.CancellationToken);
        using var client = await CdpClient.ConnectAsync(server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.CallAsync(sessionId, "Page.enable");
        await client.CallAsync(sessionId, "Network.enable");
        var navigation = await client.PostAsync(sessionId, "Page.navigate", """{"url":"https://test.local/hang"}""");
        var request = await client.WaitForEventAsync("Network.requestWillBeSent");

        var response = await client.CallAsync(sessionId, method, parameters);
        var aborted = (await client.ReceiveResponseAsync(navigation)).GetProperty("result");

        Assert.Equal("net::ERR_ABORTED", aborted.GetProperty("errorText").GetString());
        Assert.Equal(request.GetProperty("loaderId").GetString(), aborted.GetProperty("loaderId").GetString());
        Assert.False(response.GetProperty("result").TryGetProperty("errorText", out _));
        if (parameters.Contains("other", StringComparison.Ordinal))
        {
            Assert.NotEqual(aborted.GetProperty("loaderId").GetString(), response.GetProperty("result").GetProperty("loaderId").GetString());
            Assert.Equal("Other", (await client.EvaluateAsync(sessionId, "document.title")).GetString());
        }
        else
        {
            await client.WaitForEventAsync("Page.frameStoppedLoading");
            Assert.Equal(method == "Page.navigate" ? "about:blank#fragment" : "about:blank", (await client.EvaluateAsync(sessionId, "location.href")).GetString());
        }
    }

    /// <summary>
    /// A loader of <c>https://test.local/</c> that answers from another thread: <c>/hang</c> never ends, and the title of the
    /// other pages is their path.
    /// </summary>
    private sealed class NavigationLoader : DocumentLoader
    {
        public override async ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            var path = new Uri(request.Url).AbsolutePath;
            await Task.Delay(path is "/hang" ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(10), cancellationToken);
            return path switch
            {
                "/external" => new DocumentResource("") { StatusCode = 302, Headers = [new("Location", "mailto:a@example.com")] },
                "/external-after-redirect" => new DocumentResource("") { StatusCode = 302, Headers = [new("Location", "/external")] },
                "/no-content" => new DocumentResource("") { StatusCode = 204 },
                "/download" => new DocumentResource("content") { Headers = [new("Content-Type", "text/plain"), new("Content-Disposition", "attachment")] },
                "/critical-hints" => new DocumentResource("<title>/critical-hints</title>") { Headers = [new("Content-Type", "text/html"), new("Accept-CH", "Sec-CH-UA-Model"), new("Critical-CH", "Sec-CH-UA-Model")] },
                "/frame" => new DocumentResource("<title>/frame</title><iframe src='/hang'></iframe>") { Headers = [new("Content-Type", "text/html")] },
                _ => new DocumentResource("<title>" + path + "</title>") { Headers = [new("Content-Type", "text/html")] },
            };
        }
    }

    /// <summary>A page of a server that a client navigated to a URL (its events are not kept), with the <c>Page</c> and <c>Network</c> domains enabled.</summary>
    private sealed class ProtocolPage(DevToolsServer server, CdpClient client, string sessionId) : IAsyncDisposable
    {
        public CdpClient Client { get; } = client;

        public string SessionId { get; } = sessionId;

        public static async Task<ProtocolPage> OpenAsync(DocumentLoader loader, string url)
        {
#pragma warning disable CA2000 // The returned page disposes the server and the client
            var server = new DevToolsServer(new DevToolsServerOptions { DocumentLoader = loader });
            await server.StartAsync(TestContext.Current.CancellationToken);
            var client = await CdpClient.ConnectAsync(server.WebSocketEndpoint);
#pragma warning restore CA2000
            var sessionId = await client.AttachToNewPageAsync();
            await client.CallAsync(sessionId, "Page.enable");
            await client.CallAsync(sessionId, "Network.enable");
            await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"" + url + "\"}");
            client.Events.Clear();
            return new ProtocolPage(server, client, sessionId);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await server.DisposeAsync();
        }
    }

    private static async Task WaitForTitleAsync(CdpClient client, string sessionId, string title)
    {
        for (var i = 0; i < 200 && (await client.EvaluateAsync(sessionId, "document.title")).GetString() != title; i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Equal(title, (await client.EvaluateAsync(sessionId, "document.title")).GetString());
    }

    private static int CountEvents(CdpClient client, string method) => client.Events.Count(e => e.GetProperty("method").GetString() == method);

    [Theory]
    [InlineData("onbeforeunload = () => { history.replaceState(null, '', '#x'); }")]
    [InlineData("onbeforeunload = () => { location.hash = 'x'; }")]
    [InlineData("onbeforeunload = () => { queueMicrotask(() => history.pushState(null, '', '/state')); }")]
    [InlineData("onbeforeunload = () => { setTimeout(() => history.pushState(null, '', '/state')); }")]
    [InlineData("onpagehide = () => { history.replaceState(null, '', '#x'); location.href = 'file:///blocked'; }")]
    public async Task Protocol_Navigate_HistoryUpdateOfThePage_DoesNotEndTheNavigation(string script)
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);
        await client.EvaluateAsync(sessionId, script);

        var response = (await client.CallAsync(sessionId, "Page.navigate", """{"url":"https://test.local/other"}""")).GetProperty("result");

        Assert.False(response.TryGetProperty("errorText", out _), response.GetRawText());
        var navigated = await client.WaitForEventAsync("Page.frameNavigated");
        Assert.Equal(navigated.GetProperty("frame").GetProperty("loaderId").GetString(), response.GetProperty("loaderId").GetString());
        Assert.Equal("https://test.local/other", (await client.EvaluateAsync(sessionId, "location.href")).GetString());
        Assert.Equal(1, CountEvents(client, "Page.navigatedWithinDocument"));
        Assert.Equal(0, CountEvents(client, "Page.frameRequestedNavigation"));
    }

    [Theory]
    [InlineData("onhashchange = () => { location.href = '/next'; }")]
    [InlineData("onpopstate = () => { location.href = '/next'; }")]
    public async Task Protocol_Navigate_NavigationStartedByAFragmentNavigationContinues(string script)
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);
        await client.EvaluateAsync(sessionId, script);

        var response = (await client.CallAsync(sessionId, "Page.navigate", """{"url":"https://test.local/page#a"}""")).GetProperty("result");

        Assert.False(response.TryGetProperty("loaderId", out _), response.GetRawText());
        Assert.False(response.TryGetProperty("errorText", out _), response.GetRawText());
        await WaitForTitleAsync(client, sessionId, "/next");
        Assert.Equal("https://test.local/next", (await client.WaitForEventAsync("Page.frameRequestedNavigation")).GetProperty("url").GetString());
    }

    [Fact]
    public async Task Protocol_Navigate_NavigationSentRightAfterAFragmentNavigationContinues()
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);

        // The commands wait for the script: they run in the same iteration of the thread of the page
        await client.PostAsync(sessionId, "Runtime.evaluate", """{"expression":"for (const end = Date.now() + 300; Date.now() < end;) { }"}""");
        var fragment = await client.PostAsync(sessionId, "Page.navigate", """{"url":"https://test.local/page#a"}""");
        var next = await client.PostAsync(sessionId, "Page.navigate", """{"url":"https://test.local/next"}""");

        Assert.False((await client.ReceiveResponseAsync(fragment)).GetProperty("result").TryGetProperty("errorText", out _));
        var response = (await client.ReceiveResponseAsync(next)).GetProperty("result");
        Assert.False(response.TryGetProperty("errorText", out _), response.GetRawText());
        Assert.Equal("/next", (await client.EvaluateAsync(sessionId, "document.title")).GetString());
    }

    [Fact]
    public async Task Protocol_Navigate_FragmentNavigationWithPrecommitHandler()
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);
        await client.EvaluateAsync(sessionId, """
            navigation.onnavigate = e => {
              if (e.destination.url.endsWith('#prevented')) e.preventDefault();
              else e.intercept({ precommitHandler: () => new Promise((resolve, reject) => setTimeout(e.destination.url.endsWith('#rejected') ? reject : resolve, 200)) });
            };
            0
            """);

        var committed = (await client.CallAsync(sessionId, "Page.navigate", """{"url":"https://test.local/page#committed"}""")).GetProperty("result");
        Assert.False(committed.TryGetProperty("errorText", out _), committed.GetRawText());
        Assert.False(committed.TryGetProperty("loaderId", out _), committed.GetRawText());
        Assert.Equal("#committed", (await client.EvaluateAsync(sessionId, "location.hash")).GetString());
        foreach (var fragment in (string[])["prevented", "rejected"])
        {
            var aborted = (await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"https://test.local/page#" + fragment + "\"}")).GetProperty("result");
            Assert.Equal("net::ERR_ABORTED", aborted.GetProperty("errorText").GetString());
            Assert.Equal("#committed", (await client.EvaluateAsync(sessionId, "location.hash")).GetString());
        }
    }

    [Theory]
    [InlineData("Page.navigate", """{"url":"https://test.local/other"}""", 0)]
    [InlineData("Page.reload", "{}", 0)]
    [InlineData("Runtime.evaluate", """{"expression":"location.href = '/other'"}""", 1)]
    public async Task Protocol_FrameRequestedNavigation_IsSentForTheNavigationsOfThePageOnly(string method, string parameters, int expectedCount)
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);
        var replaced = await client.PostAsync(sessionId, "Page.navigate", """{"url":"https://test.local/hang"}""");
        await client.WaitForEventAsync("Network.requestWillBeSent");

        await client.CallAsync(sessionId, method, parameters);
        var navigated = await client.WaitForEventAsync("Page.frameNavigated");

        Assert.Equal(method is "Page.reload" ? "https://test.local/page" : "https://test.local/other", navigated.GetProperty("frame").GetProperty("url").GetString());
        Assert.Equal("net::ERR_ABORTED", (await client.ReceiveResponseAsync(replaced)).GetProperty("result").GetProperty("errorText").GetString());
        Assert.Equal(expectedCount, CountEvents(client, "Page.frameRequestedNavigation"));
    }

    [Fact]
    public async Task Protocol_Navigate_NavigationRestartedForTheClientHints_ReturnsItsDocument()
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);

        var response = (await client.CallAsync(sessionId, "Page.navigate", """{"url":"https://test.local/critical-hints"}""")).GetProperty("result");

        Assert.Equal(2, CountEvents(client, "Network.requestWillBeSent"));
        Assert.False(response.TryGetProperty("errorText", out _), response.GetRawText());
        Assert.Equal((await client.WaitForEventAsync("Page.frameNavigated")).GetProperty("frame").GetProperty("loaderId").GetString(), response.GetProperty("loaderId").GetString());
    }

    [Fact]
    public async Task Protocol_StopLoading_StopsTheNavigationOfAChildFrameStartedByTheClient()
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);
        await client.EvaluateAsync(sessionId, "document.body.append(document.createElement('iframe'))");
        var frameId = (await client.WaitForEventAsync("Page.frameAttached")).GetProperty("frameId").GetString();
        var navigation = await client.PostAsync(sessionId, "Page.navigate", "{\"url\":\"https://test.local/hang\",\"frameId\":\"" + frameId + "\"}");
        var request = await client.WaitForEventAsync("Network.requestWillBeSent");

        await client.CallAsync(sessionId, "Page.stopLoading");

        Assert.Equal("net::ERR_ABORTED", (await client.ReceiveResponseAsync(navigation)).GetProperty("result").GetProperty("errorText").GetString());
        await client.WaitForEventAsync("Network.loadingFailed", e => e.GetProperty("requestId").GetString() == request.GetProperty("requestId").GetString());
    }

    [Theory]
    [InlineData("<embed src='/content'>")]
    [InlineData("<object data='/content'></object>")]
    [InlineData("""<script type="speculationrules">{ "prefetch": [{ "urls": ["/content"] }] }</script>""")]
    public async Task Protocol_DocumentsLoadedByThePage_AreNotNavigationsOfItsFrame(string html)
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);
        var navigation = await client.PostAsync(sessionId, "Page.navigate", """{"url":"https://test.local/hang"}""");
        var request = await client.WaitForEventAsync("Network.requestWillBeSent");

        await client.EvaluateAsync(sessionId, "document.body.append(document.createRange().createContextualFragment(" + CdpClient.ToJson(html) + ")); 0");
        await client.WaitForEventAsync("Network.loadingFinished");
        await client.CallAsync(sessionId, "Page.stopLoading");

        var response = (await client.ReceiveResponseAsync(navigation)).GetProperty("result");
        Assert.Equal(request.GetProperty("loaderId").GetString(), response.GetProperty("loaderId").GetString());
        Assert.Equal(1, CountEvents(client, "Page.frameStartedLoading"));
        Assert.Equal(0, CountEvents(client, "Page.frameRequestedNavigation"));
    }

    [Theory]
    [InlineData("about:blank#fragment")]
    [InlineData("https://test.local/no-content")]
    [InlineData("mailto:a@example.com")]
    public async Task Protocol_Navigate_ChildFrameWhoseNavigationEndsWithoutDocument_DoesNotDelayTheLoadEvent(string url)
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "about:blank");
        var (client, sessionId) = (page.Client, page.SessionId);
        await client.CallAsync(sessionId, "Page.navigate", """{"url":"https://test.local/frame"}""");
        var request = await client.WaitForEventAsync("Network.requestWillBeSent", e => e.GetProperty("request").GetProperty("url").GetString() == "https://test.local/hang");
        Assert.Equal(0, CountEvents(client, "Page.loadEventFired"));
        var frameId = request.GetProperty("frameId").GetString()!;

        await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"" + url + "\",\"frameId\":\"" + frameId + "\"}");

        await client.WaitForEventAsync("Page.loadEventFired");
        await client.WaitForEventAsync("Page.frameStoppedLoading", e => e.GetProperty("frameId").GetString() == frameId);
    }

    [Theory]
    [InlineData("external")]
    [InlineData("external-after-redirect")]
    [InlineData("no-content")]
    [InlineData("download")]
    public async Task Protocol_Navigate_NavigationThatEndsWithoutDocument_IsAborted(string path)
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);

        var response = (await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"https://test.local/" + path + "\"}")).GetProperty("result");

        Assert.Equal("net::ERR_ABORTED", response.GetProperty("errorText").GetString());
        Assert.Equal((await client.WaitForEventAsync("Network.requestWillBeSent")).GetProperty("loaderId").GetString(), response.GetProperty("loaderId").GetString());
        await client.WaitForEventAsync("Page.frameStoppedLoading");
        Assert.Equal("/page", (await client.EvaluateAsync(sessionId, "document.title")).GetString());

        // The next navigation is not affected, and the events of the previous one are sent once
        await client.CallAsync(sessionId, "Page.navigate", """{"url":"https://test.local/other"}""");
        await client.WaitForEventAsync("Page.loadEventFired");
        Assert.Equal("/other", (await client.EvaluateAsync(sessionId, "document.title")).GetString());
        Assert.Equal(["Page.frameStartedLoading", "Page.frameStoppedLoading", "Page.frameStartedLoading", "Page.frameNavigated"], client.Events.Select(e => e.GetProperty("method").GetString()!).Where(name => name is "Page.frameStartedLoading" or "Page.frameStoppedLoading" or "Page.frameNavigated").Take(4));
    }

    [Theory]
    [InlineData("window.stop()")]
    [InlineData("history.back()")]
    public async Task Protocol_Navigate_NavigationStoppedByThePage_IsAborted(string script)
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);
        await client.CallAsync(sessionId, "Page.navigate", """{"url":"https://test.local/page#a"}""");
        await client.WaitForEventAsync("Page.navigatedWithinDocument");
        var navigation = await client.PostAsync(sessionId, "Page.navigate", """{"url":"https://test.local/hang"}""");
        await client.WaitForEventAsync("Page.frameStartedLoading");

        await client.EvaluateAsync(sessionId, script);

        Assert.Equal("net::ERR_ABORTED", (await client.ReceiveResponseAsync(navigation)).GetProperty("result").GetProperty("errorText").GetString());
        await client.WaitForEventAsync("Page.frameStoppedLoading");
    }

    [Theory]
    [InlineData("https://test.local/other")]
    [InlineData("https://test.local/hang#a")]
    public async Task Protocol_Navigate_ReplacesAnOngoingReload(string url)
    {
        var hang = false;
        await using var page = await ProtocolPage.OpenAsync(new SwitchLoader(() => hang), "https://test.local/hang");
        var (client, sessionId) = (page.Client, page.SessionId);
        hang = true;
        await client.CallAsync(sessionId, "Page.reload");
        await client.WaitForEventAsync("Network.requestWillBeSent");

        var response = (await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"" + url + "\"}")).GetProperty("result");

        Assert.False(response.TryGetProperty("errorText", out _), response.GetRawText());
        Assert.Equal(url, (await client.EvaluateAsync(sessionId, "location.href")).GetString());
    }

    /// <summary>A loader whose requests of <c>/hang</c> never end while a function returns true.</summary>
    private sealed class SwitchLoader(Func<bool> hangs) : DocumentLoader
    {
        public override async ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(request.Url.Contains("/hang", StringComparison.Ordinal) && hangs() ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(10), cancellationToken);
            return new DocumentResource("<p>page</p>") { Headers = [new("Content-Type", "text/html")] };
        }
    }

    [Theory]
    [InlineData("external")]
    [InlineData("no-content")]
    public async Task Protocol_PopupWhoseNavigationEndsWithoutDocument_IsReportedAsAboutBlank(string path)
    {
        await using var page = await ProtocolPage.OpenAsync(new NavigationLoader(), "https://test.local/page");
        var (client, sessionId) = (page.Client, page.SessionId);
        await client.CallAsync(sessionId: null, "Target.setAutoAttach", """{"autoAttach":true,"waitForDebuggerOnStart":true,"flatten":true}""");
        await client.EvaluateAsync(sessionId, "window.open('/" + path + "'); 0");
        var popupId = (await client.WaitForEventAsync("Target.attachedToTarget", e => e.GetProperty("waitingForDebugger").GetBoolean())).GetProperty("sessionId").GetString()!;
        await client.CallAsync(popupId, "Page.enable");
        await client.CallAsync(popupId, "Runtime.runIfWaitingForDebugger");

        var navigated = await client.WaitForEventAsync("Page.frameNavigated");

        Assert.Equal("about:blank", navigated.GetProperty("frame").GetProperty("url").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Protocol_ResponseWhoseBodyFails_IsReported(bool isCanceled)
    {
        var url = fixture.AddPage("body-fails.html", "<p>body</p>");

        // The cases of a theory can run in parallel
        var path = isCanceled ? "/canceled" : "/truncated";
        fixture.AddResource(path, _ => new DocumentResource("start") { RemainingContentBytes = ReadAsync() });
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"" + url + "\"}");
        await client.CallAsync(sessionId, "Network.enable");

        var result = await client.EvaluateAsync(sessionId, "(async () => { const controller = new AbortController(); const response = fetch('" + path + "', { signal: controller.signal }).then(() => 'loaded', e => e.name); setTimeout(() => controller.abort(), " + (isCanceled ? "200" : "1000000") + "); return await response; })()");

        Assert.Equal(isCanceled ? "AbortError" : "TypeError", result.GetString());
        var request = await client.WaitForEventAsync("Network.requestWillBeSent", e => e.GetProperty("request").GetProperty("url").GetString() == "https://test.local" + path);
        var failed = await client.WaitForEventAsync("Network.loadingFailed", e => e.GetProperty("requestId").GetString() == request.GetProperty("requestId").GetString());
        Assert.Equal(isCanceled ? "net::ERR_ABORTED" : "net::ERR_FAILED", failed.GetProperty("errorText").GetString());
        Assert.Equal(isCanceled, failed.GetProperty("canceled").GetBoolean());

        async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new byte[] { 65 };
            if (isCanceled)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            throw new IOException("The connection is cut");
        }
    }

    [Fact]
    public async Task Protocol_ResponseBodies_AreKeptWhileTheNetworkDomainIsEnabled()
    {
        var url = fixture.AddPage("bodies.html", "<p>bodies</p>");
        fixture.AddResource("numbered", request => new DocumentResource("body of " + request.Url));
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"" + url + "\"}");
        await client.CallAsync(sessionId, "Network.enable");

        await client.EvaluateAsync(sessionId, "(async () => { for (let i = 1; i <= 210; i++) await (await fetch('/numbered?' + i)).text(); })()");
        var requestIds = new List<string>();
        for (var i = 1; i <= 210; i++)
        {
            var requestUrl = "https://test.local/numbered?" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var requestId = (await client.WaitForEventAsync("Network.requestWillBeSent", e => e.GetProperty("request").GetProperty("url").GetString() == requestUrl)).GetProperty("requestId").GetString()!;
            requestIds.Add(requestId);
            var body = await client.CallAsync(sessionId, "Network.getResponseBody", "{\"requestId\":\"" + requestId + "\"}");
            Assert.Equal("body of " + requestUrl, body.GetProperty("result").GetProperty("body").GetString());
        }

        await client.CallAsync(sessionId, "Network.disable");
        var released = await client.CallAsync(sessionId, "Network.getResponseBody", "{\"requestId\":\"" + requestIds[^1] + "\"}");
        Assert.True(released.TryGetProperty("error", out _), released.GetRawText());
    }

    [Fact]
    public void BodyStore_RemovesTheOldestBodies()
    {
        var store = new Network.BodyStore(maxSize: 10 * (1000 + Network.BodyStore.EntrySize));
        for (var i = 0; i < 25; i++)
        {
            Add("r" + i, 1000);
        }

        Assert.Equal(10, store.Count);
        Assert.All(Enumerable.Range(0, 15), i => Assert.False(store.TryGetValue("r" + i, out _)));
        Assert.All(Enumerable.Range(15, 10), i => Assert.True(store.TryGetValue("r" + i, out _)));

        // A body larger than the limit is not kept, and does not remove the other ones
        Add("large", 20_000);
        Assert.False(store.TryGetValue("large", out _));
        Assert.Equal(10, store.Count);

        // A body replaces the previous one of the request, that is not counted anymore
        Add("r20", 500);
        Add("r20", 1000);
        Assert.Equal(10, store.Count);
        Assert.True(store.TryGetValue("r15", out _));

        Add("medium", 5000);
        Assert.False(store.TryGetValue("r15", out _));
        Assert.True(store.TryGetValue("medium", out _));

        void Add(string id, int size) => store.Add(id, new Network.StoredBody(new Network.ResponseBody(Content: null, new byte[size]), PostData: null, size));
    }

    [Fact]
    public async Task Protocol_ResponseBody_IsNotCopied()
    {
        var bytes = "complete body"u8.ToArray();
        var resource = new DocumentResource(bytes);
        var (client, connection, run) = await CreateConnectionAsync(new DevToolsServerOptions { DocumentLoader = new ResourceLoader(resource) });
        using (connection)
        {
            using (client)
            {
                var sessionId = await client.AttachToNewPageAsync();
                await client.CallAsync(sessionId, "Network.enable");
                var page = connection.Browser.GetTargets().Single();
                var loaded = await page.Context.Engine.InvokeAsync(() => page.Context.Loader.LoadAsync(new DocumentRequest("https://test.local/body") { BrowsingContext = page.BrowsingContext }, CancellationToken.None).AsTask());
                var request = await client.WaitForEventAsync("Network.requestWillBeSent");
                var body = page.Context.Loader.GetResponseBody(page, request.GetProperty("requestId").GetString()!);

                // The page and the clients get the bytes of the loader
                Assert.Same(resource, loaded);
                Assert.NotNull(body);
                Assert.True(body.Value.Bytes.Equals(bytes), "The memory of the body is the one of the loader");
            }

            await run.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        }
    }

    private sealed class ResourceLoader(DocumentResource resource) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken) => ValueTask.FromResult<DocumentResource?>(resource);
    }

    [Theory]
    [InlineData("Basic", "basic", "")]
    [InlineData("Basic realm=\"My \\\"quoted\\\" realm\", charset=\"UTF-8\"", "basic", "My \"quoted\" realm")]
    [InlineData("Digest qop=\"auth, realm=x\", REALM = token, nonce=\"1\"", "digest", "token")]
    [InlineData("Basic realm=", "basic", "")]
    [InlineData("Basic realm=\"open", "basic", "open")]
    [InlineData("Basic realm=\"open\\", "basic", "open\\")]
    [InlineData("", "", "")]
    public void ParseChallenge(string challenge, string scheme, string realm)
    {
        Assert.Equal((scheme, realm), Network.ContextLoader.ParseChallenge(challenge));
    }

    [Fact]
    public async Task Protocol_AuthRequired_HasTheRealm()
    {
        var url = fixture.AddResource("auth-realm.html", request => request.Headers.Any(header => header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            ? new DocumentResource("<title>Signed in</title>") { Headers = [new("Content-Type", "text/html")] }
            : new DocumentResource("401") { StatusCode = 401, Headers = [new("WWW-Authenticate", "Basic realm=\"My realm\"")] });
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.CallAsync(sessionId, "Fetch.enable", """{"handleAuthRequests":true}""");
        var navigation = await client.PostAsync(sessionId, "Page.navigate", "{\"url\":\"" + url + "\"}");
        var paused = await client.WaitForEventAsync("Fetch.requestPaused");
        await client.CallAsync(sessionId, "Fetch.continueRequest", "{\"requestId\":\"" + paused.GetProperty("requestId").GetString() + "\"}");

        var auth = await client.WaitForEventAsync("Fetch.authRequired");
        await client.CallAsync(sessionId, "Fetch.continueWithAuth", "{\"requestId\":\"" + auth.GetProperty("requestId").GetString() + "\",\"authChallengeResponse\":{\"response\":\"ProvideCredentials\",\"username\":\"u\",\"password\":\"p\"}}");
        await client.ReceiveResponseAsync(navigation);

        Assert.Equal("""{"source":"Server","origin":"https://test.local","scheme":"basic","realm":"My realm"}""", auth.GetProperty("authChallenge").GetRawText());
        Assert.Equal("Signed in", (await client.EvaluateAsync(sessionId, "document.title")).GetString());
    }

    [Fact]
    public void ScriptCache_LimitsTheSizeOfTheScripts()
    {
        var padding = new string('x', 1_000_000);
        for (var i = 0; i < 20; i++)
        {
            Assert.NotNull(Runtime.ScriptCache.GetOrParse("('" + i + padding + "').length"));
        }

        Assert.InRange(Runtime.ScriptCache.Scripts.Size, 0, Runtime.ScriptCache.Scripts.Capacity);

        // The scripts that the clients evaluate again are parsed once
        const string Script = "function injected() { return 'cached script'; } injected()";
        Assert.Same(Runtime.ScriptCache.GetOrParse(Script), Runtime.ScriptCache.GetOrParse(new string(Script.AsSpan())));
        Assert.Null(Runtime.ScriptCache.GetOrParse("not a script"));
    }

    [Fact]
    public async Task ScriptCacheOption_IsUsedByTheEngine()
    {
        var cache = new JavaScript.JavaScriptScriptCache();
        await using var server = new DevToolsServer(new DevToolsServerOptions
        {
            DocumentLoader = new ScriptLoader(),
            ScriptEngineOptions = new JavaScript.JavaScriptScriptEngineOptions { ScriptCache = cache },
        });
        await server.StartAsync(TestContext.Current.CancellationToken);
        using var client = await CdpClient.ConnectAsync(server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.CallAsync(sessionId, "Page.navigate", """{"url":"https://test.local/"}""");

        // The document can still be loading once the navigation is committed
        for (var i = 0; i < 600 && cache.Count == 0; i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.NotEqual(0, cache.Count);
    }

    private sealed class ScriptLoader : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            var isScript = request.Url.EndsWith(".js", StringComparison.Ordinal);
            return ValueTask.FromResult<DocumentResource?>(new DocumentResource(isScript ? "window.loaded = true;" : "<script src=script.js></script>") { Headers = [new("Content-Type", isScript ? "text/javascript" : "text/html")] });
        }
    }

    [Fact]
    public async Task Protocol_GetBoxModel()
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.EvaluateAsync(sessionId, """
            document.body.innerHTML = '<style>body { margin: 0 } div { width: 100px; height: 50px; padding: 10px; border: 5px solid; margin: 20px } #rotated { width: 40px; height: 20px; margin: 0; padding: 0; border: 0; transform: rotate(90deg) }</style><div id=box></div><div id=rotated></div><p id=none hidden></p>'
            """);

        var model = (await GetBoxModelAsync("box")).GetProperty("result").GetProperty("model");
        Assert.Equal("[35,35,135,35,135,85,35,85]", model.GetProperty("content").GetRawText());
        Assert.Equal("[25,25,145,25,145,95,25,95]", model.GetProperty("padding").GetRawText());
        Assert.Equal("[20,20,150,20,150,100,20,100]", model.GetProperty("border").GetRawText());
        Assert.Equal("[0,0,170,0,170,120,0,120]", model.GetProperty("margin").GetRawText());
        Assert.Equal(130, model.GetProperty("width").GetInt32());
        Assert.Equal(80, model.GetProperty("height").GetInt32());

        // The quads are the corners of the transformed box: the first one is its top left corner before the transform
        var rotated = (await GetBoxModelAsync("rotated")).GetProperty("result").GetProperty("model").GetProperty("border").EnumerateArray().Select(value => Math.Round(value.GetDouble(), MidpointRounding.ToEven)).ToArray();
        Assert.Equal([30, 110, 30, 150, 10, 150, 10, 110], rotated);
        Assert.Equal("Could not compute box model.", (await GetBoxModelAsync("none")).GetProperty("error").GetProperty("message").GetString());

        async Task<System.Text.Json.JsonElement> GetBoxModelAsync(string id)
        {
            var element = await client.CallAsync(sessionId, "Runtime.evaluate", "{\"expression\":\"document.getElementById('" + id + "')\"}");
            return await client.CallAsync(sessionId, "DOM.getBoxModel", "{\"objectId\":\"" + element.GetProperty("result").GetProperty("result").GetProperty("objectId").GetString() + "\"}");
        }
    }

    [Theory]
    [InlineData("""{"name":"a","value":"b; HttpOnly; Path=/zz","url":"https://test.local/"}""", "error", null)]
    [InlineData("""{"name":"a=b","value":"c","url":"https://test.local/"}""", "error", null)]
    [InlineData("""{"name":"a","value":"b"}""", "error", null)]
    [InlineData("""{"name":"a","value":"b","url":"http://test.local/x/y"}""", "True", "a=b;test.local;/;False;False;session")]
    [InlineData("""{"name":"a","value":"b","domain":".test.local","path":"/p","secure":true,"httpOnly":true,"expires":-1}""", "True", "a=b;.test.local;/p;True;True;session")]
    [InlineData("""{"name":"a","value":"é=1","url":"https://test.local/","expires":1e12}""", "True", "a=é=1;test.local;/;True;False;expires")]
    [InlineData("""{"name":"a","value":"b","url":"https://test.local/","expires":1e300}""", "True", "a=b;test.local;/;True;False;expires")]
    [InlineData("""{"name":"a","value":"b","url":"https://test.local/","expires":1}""", "True", null)]
    public async Task Protocol_SetCookie(string parameters, string expectedResult, string? expectedCookie)
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();

        var response = await client.CallAsync(sessionId, "Network.setCookie", parameters);
        var cookies = (await client.CallAsync(sessionId, "Storage.getCookies")).GetProperty("result").GetProperty("cookies").EnumerateArray().Select(Format).ToArray();

        Assert.Equal(expectedResult, response.TryGetProperty("error", out _) ? "error" : response.GetProperty("result").GetProperty("success").GetBoolean().ToString());
        Assert.Equal(expectedCookie is null ? [] : [expectedCookie], cookies);

        static string Format(System.Text.Json.JsonElement cookie)
            => cookie.GetProperty("name").GetString() + "=" + cookie.GetProperty("value").GetString() + ";" + cookie.GetProperty("domain").GetString() + ";" + cookie.GetProperty("path").GetString() + ";" + cookie.GetProperty("secure").GetBoolean() + ";" + cookie.GetProperty("httpOnly").GetBoolean() + ";" + (cookie.GetProperty("session").GetBoolean() ? "session" : "expires");
    }

    [Fact]
    public async Task Protocol_SetCookies_StoresAllTheCookiesOrNone()
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();

        var invalid = await client.CallAsync(sessionId, "Storage.setCookies", """{"cookies":[{"name":"a","value":"1","url":"https://test.local/"},{"name":"b","value":"2;3","url":"https://test.local/"}]}""");
        Assert.Equal(-32602, invalid.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Empty((await client.CallAsync(sessionId, "Storage.getCookies")).GetProperty("result").GetProperty("cookies").EnumerateArray());

        await client.CallAsync(sessionId, "Storage.setCookies", """{"cookies":[{"name":"a","value":"1","url":"https://test.local/"},{"name":"b","value":"2","url":"https://test.local/"}]}""");
        Assert.Equal(2, (await client.CallAsync(sessionId, "Storage.getCookies")).GetProperty("result").GetProperty("cookies").GetArrayLength());

        await client.CallAsync(sessionId, "Storage.clearCookies");
        Assert.Empty((await client.CallAsync(sessionId, "Storage.getCookies")).GetProperty("result").GetProperty("cookies").EnumerateArray());
    }

    [Fact]
    public async Task Protocol_Evaluate_UserGestureAndReplMode()
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();

        Assert.Equal("false", await EvaluateAsync("navigator.userActivation.isActive", ""));
        Assert.Equal("true", await EvaluateAsync("navigator.userActivation.isActive", ",\"userGesture\":true"));
        Assert.Equal("3", await EvaluateAsync("await Promise.resolve(3)", ",\"replMode\":true"));
        Assert.Equal("5", await EvaluateAsync("2 + 3", ",\"replMode\":true"));

        // The await of the top level is only for the REPL
        var script = await client.CallAsync(sessionId, "Runtime.evaluate", """{"expression":"await Promise.resolve(3)"}""");
        Assert.True(script.GetProperty("result").TryGetProperty("exceptionDetails", out _));

        async Task<string> EvaluateAsync(string expression, string options)
        {
            var response = await client.CallAsync(sessionId, "Runtime.evaluate", "{\"returnByValue\":true,\"expression\":" + CdpClient.ToJson(expression) + options + "}");
            return response.GetProperty("result").GetProperty("result").GetProperty("value").GetRawText();
        }
    }

    [Fact]
    public async Task Protocol_GetTargets_DoesNotReadTheTitleDuringATask()
    {
        var url = fixture.AddPage("titles.html", "<title>before</title>");
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var (targetId, sessionId) = await client.CreatePageAsync();
        await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"" + url + "\"}");
        await client.EvaluateAsync(sessionId, "document.readyState === 'complete' ? 0 : new Promise(resolve => addEventListener('load', resolve))");
        Assert.Equal("before", await GetTitleAsync());

        // The task changes the title, then waits for the client in the middle of its work
        await client.CallAsync(sessionId, "Fetch.enable");
        var evaluation = await client.PostAsync(sessionId, "Runtime.evaluate", """{"expression":"document.title = 'middle'; var x = new XMLHttpRequest(); x.open('GET', '/titles.html', false); x.send(); document.title = 'after'"}""");
        var paused = await client.WaitForEventAsync("Fetch.requestPaused");
        Assert.Equal("before", await GetTitleAsync());

        await client.CallAsync(sessionId, "Fetch.continueRequest", "{\"requestId\":\"" + paused.GetProperty("requestId").GetString() + "\"}");
        await client.ReceiveResponseAsync(evaluation);
        Assert.Equal("after", await GetTitleAsync());

        async Task<string?> GetTitleAsync()
        {
            var targets = await client.CallAsync(sessionId: null, "Target.getTargets");
            return targets.GetProperty("result").GetProperty("targetInfos").EnumerateArray().Single(target => target.GetProperty("targetId").GetString() == targetId).GetProperty("title").GetString();
        }
    }

    [Fact]
    public async Task Protocol_ScrollIntoViewIfNeeded()
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.EvaluateAsync(sessionId, """
            document.body.innerHTML = '<style>* { margin: 0; padding: 0; border: 0 } #scroller { width: 200px; height: 100px; overflow: auto } #inner { height: 20px } iframe { display: block; height: 100px }</style><div id=scroller><div style="height: 300px"></div><div id=inner></div><div style="height: 500px"></div></div><div style="height: 3000px"></div><iframe srcdoc="<button id=button style=\'position: absolute; top: 30px; height: 20px\'></button>"></iframe><div style="height: 3000px"></div>'
            """);
        await client.EvaluateAsync(sessionId, "new Promise(resolve => { const check = () => document.querySelector('iframe').contentDocument.getElementById('button') ? resolve() : setTimeout(check, 10); check(); })");

        // In a scroll container: the element is in the viewport of the window, but clipped
        await ScrollAsync("document.getElementById('inner')");
        Assert.Equal("[260,0]", await GetPositionsAsync());

        // A visible element is not scrolled
        await client.EvaluateAsync(sessionId, "document.getElementById('scroller').scrollTop = 230");
        await ScrollAsync("document.getElementById('inner')");
        Assert.Equal("[230,0]", await GetPositionsAsync());

        // A rectangle of the content of the scroll container
        await ScrollAsync("document.getElementById('scroller')", ",\"rect\":{\"x\":0,\"y\":100,\"width\":10,\"height\":10}");
        Assert.Equal("[285,0]", await GetPositionsAsync());

        // In a frame below the viewport of the page
        await ScrollAsync("document.querySelector('iframe').contentDocument.getElementById('button')");
        Assert.True((await client.EvaluateAsync(sessionId, "(rect => rect.top + 30 >= 0 && rect.top + 50 <= innerHeight)(document.querySelector('iframe').getBoundingClientRect())")).GetBoolean(), await GetPositionsAsync());

        // An element larger than the viewport, that is partially visible: its closest edge is scrolled to the one of the viewport
        await client.EvaluateAsync(sessionId, "scrollTo(0, 0); document.body.innerHTML = '<div id=scroller></div><div id=large style=\"position: absolute; top: ' + (innerHeight - 10) + 'px; width: 10px; height: ' + (innerHeight * 3) + 'px\"></div>'");
        await ScrollAsync("document.getElementById('large')");
        Assert.True((await client.EvaluateAsync(sessionId, "scrollY === innerHeight - 10")).GetBoolean(), await GetPositionsAsync());

        async Task<string> GetPositionsAsync() => (await client.EvaluateAsync(sessionId, "[document.getElementById('scroller').scrollTop, scrollY]")).GetRawText();

        async Task ScrollAsync(string element, string rect = "")
        {
            var node = await client.CallAsync(sessionId, "Runtime.evaluate", "{\"expression\":\"" + element + "\"}");
            var response = await client.CallAsync(sessionId, "DOM.scrollIntoViewIfNeeded", "{\"objectId\":\"" + node.GetProperty("result").GetProperty("result").GetProperty("objectId").GetString() + "\"" + rect + "}");
            Assert.True(response.TryGetProperty("result", out _), response.GetRawText());
        }
    }

    [Fact]
    public async Task Protocol_UnknownCommands_AreErrorsInAllTheDomains()
    {
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();

        foreach (var domain in (string[])["Accessibility", "Audits", "Browser", "CSS", "DOM", "Debugger", "Emulation", "Fetch", "Input", "IO", "Log", "Network", "Overlay", "Page", "Performance", "Profiler", "Runtime", "Security", "ServiceWorker", "Storage", "Target", "Unknown"])
        {
            var response = await client.CallAsync(sessionId, domain + ".nope");
            Assert.Equal("{\"code\":-32601,\"message\":\"'" + domain + ".nope' wasn't found\"}", response.TryGetProperty("error", out var error) ? error.GetRawText().Replace("\\u0027", "'", StringComparison.Ordinal) : response.GetRawText());
        }

        foreach (var method in Targets.IgnoredCommands.Names)
        {
            var response = await client.CallAsync(sessionId, method);
            Assert.True(response.TryGetProperty("result", out _), method);
        }
    }

    [Fact]
    public async Task Protocol_SetBlockedURLs()
    {
        var url = fixture.AddPage("blocked.html", "<p>blocked</p>");
        fixture.AddResource("blocked-resource", _ => new DocumentResource("content"));
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"" + url + "\"}");
        await client.CallAsync(sessionId, "Network.enable");
        await client.CallAsync(sessionId, "Network.setBlockedURLs", """{"urls":["*test.local*resource*"]}""");

        Assert.Equal("TypeError", (await FetchAsync("/blocked-resource?1")).GetString());
        Assert.DoesNotContain(fixture.Requests, request => request.Url == "https://test.local/blocked-resource?1");
        var failed = await client.WaitForEventAsync("Network.loadingFailed");
        Assert.Equal("inspector", failed.GetProperty("blockedReason").GetString());

        // The other URLs, then all of them once the list is empty
        Assert.Equal("200", (await FetchAsync("/blocked.html")).GetString());
        await client.CallAsync(sessionId, "Network.setBlockedURLs", """{"urls":[]}""");
        Assert.Equal("200", (await FetchAsync("/blocked-resource?2")).GetString());

        Task<System.Text.Json.JsonElement> FetchAsync(string path) => client.EvaluateAsync(sessionId, "fetch('" + path + "').then(r => '' + r.status, e => e.name)");
    }

    [Theory]
    [InlineData("""{"urls":["*b.test*"]}""", "https://b.test/x", true)]
    [InlineData("""{"urls":["*b.test*"]}""", "https://c.test/x", false)]
    [InlineData("""{"urls":["b.test"]}""", "https://b.test/x", true)]
    [InlineData("""{"urls":["/x*b.test"]}""", "https://b.test/x", false)]
    [InlineData("""{"urls":[""]}""", "https://b.test/x", true)]
    [InlineData("""{"urls":["B.test"]}""", "https://b.test/x", false)]
    [InlineData("""{"urls":[]}""", "https://b.test/x", false)]
    [InlineData("{}", "https://b.test/x", false)]
    [InlineData("""{"urlPatterns":[{"urlPattern":"https://b.test/keep/*","block":false},{"urlPattern":"https://b.test/*","block":true}]}""", "https://b.test/x", true)]
    [InlineData("""{"urlPatterns":[{"urlPattern":"https://b.test/keep/*","block":false},{"urlPattern":"https://b.test/*","block":true}]}""", "https://b.test/keep/x", false)]
    public void UrlBlockList_IsMatch(string parameters, string url, bool expected)
    {
        using var document = System.Text.Json.JsonDocument.Parse(parameters);
        Assert.Equal(expected, new Network.UrlBlockList(document.RootElement).IsMatch(url));
    }

    [Fact]
    public async Task Protocol_SetScriptExecutionDisabled_AfterThePageRuns()
    {
        var url = fixture.AddPage("scripts.html", "<title>static</title><noscript><p id=noscript></p></noscript><button onclick=\"document.title = 'clicked'\">Go</button><script>document.title = 'script'; setInterval(() => window.ticks = (window.ticks ?? 0) + 1, 1)</script>");
        using var client = await CdpClient.ConnectAsync(fixture.Server.WebSocketEndpoint);
        var sessionId = await client.AttachToNewPageAsync();
        await NavigateAsync();
        Assert.Equal("script", (await client.EvaluateAsync(sessionId, "document.title")).GetString());

        // The scripts of the page stop, and the client can still evaluate its own
        await client.CallAsync(sessionId, "Emulation.setScriptExecutionDisabled", """{"value":true}""");
        await client.EvaluateAsync(sessionId, "window.ticks = 0; document.querySelector('button').click()");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal("[0,\"script\"]", (await client.EvaluateAsync(sessionId, "[window.ticks, document.title]")).GetRawText());

        // The next documents have no scripts
        await NavigateAsync();
        Assert.Equal("[\"static\",true]", (await client.EvaluateAsync(sessionId, "[document.title, document.getElementById('noscript') !== null]")).GetRawText());

        await client.CallAsync(sessionId, "Emulation.setScriptExecutionDisabled", """{"value":false}""");
        await NavigateAsync();
        Assert.Equal("script", (await client.EvaluateAsync(sessionId, "document.title")).GetString());

        async Task NavigateAsync()
        {
            await client.CallAsync(sessionId, "Page.navigate", "{\"url\":\"" + url + "\"}");
            for (var i = 0; i < 600 && (await client.EvaluateAsync(sessionId, "document.readyState")).GetString() != "complete"; i++)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }
    }

    [Fact]
    public async Task ConnectOverCDP_WebSocketEndpoint()
    {
        using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync(fixture.Server.WebSocketEndpoint.ToString());
        await using var context = await browser.NewContextAsync(new() { Locale = "fr-FR", TimezoneId = "Europe/Paris", UserAgent = "Custom agent" });
        var page = await context.NewPageAsync();

        Assert.Equal("fr-FR", await page.EvaluateAsync<string>("() => navigator.language"));
        Assert.Equal("Europe/Paris", await page.EvaluateAsync<string>("() => Intl.DateTimeFormat().resolvedOptions().timeZone"));
        Assert.Equal("Custom agent", await page.EvaluateAsync<string>("() => navigator.userAgent"));
    }

    [Fact]
    public async Task DriverFeatures_TracingClockLocatorHandlersAndAriaSnapshots()
    {
        // These features run in the driver of Playwright: they work as with Chromium
        var url = fixture.AddPage("driver.html", "<h1>Title</h1><button>Go</button><div id=overlay hidden><button onclick='this.parentElement.hidden = true'>Close</button></div><script>setTimeout(() => document.getElementById('overlay').hidden = false, 50)</script>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true });
        await page.Clock.InstallAsync(new() { TimeString = "2024-02-02T08:00:00Z" });
        await page.AddLocatorHandlerAsync(page.Locator("#overlay"), overlay => overlay.Locator("button").ClickAsync());

        await page.GotoAsync(url);
        await page.Clock.RunForAsync(100);
        await page.GetByRole(AriaRole.Button, new() { Name = "Go" }).ClickAsync();
        var tracePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        await context.Tracing.StopAsync(new() { Path = tracePath });

        try
        {
            Assert.Equal(2024, await page.EvaluateAsync<int>("() => new Date().getUTCFullYear()"));
            await Expect(page.Locator("body")).ToMatchAriaSnapshotAsync("""
                - heading "Title" [level=1]
                - button "Go"
                """);
            Assert.True(new FileInfo(tracePath).Length > 0);
        }
        finally
        {
            File.Delete(tracePath);
        }
    }

    [Fact]
    public async Task DriverFeatures_HarRecording()
    {
        var url = fixture.AddPage("har.html", "<p>har</p>");
        var harPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".har");
        try
        {
            var context = await fixture.Browser.NewContextAsync(new() { RecordHarPath = harPath });
            var page = await context.NewPageAsync();
            await page.GotoAsync(url);
            await context.CloseAsync();

            Assert.Contains(url, await File.ReadAllTextAsync(harPath, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(harPath);
        }
    }

    [Theory]
    [InlineData("*", "https://example.com/", true)]
    [InlineData("", "", true)]
    [InlineData("", "a", false)]
    [InlineData("https://example.com/*", "https://example.com/a/b", true)]
    [InlineData("https://example.com/*", "http://example.com/a", false)]
    [InlineData("*.png", "https://example.com/image.png", true)]
    [InlineData("*.png", "https://example.com/image.png?x=1", false)]
    [InlineData("https://example.com/?", "https://example.com/a", true)]
    [InlineData("https://example.com/?", "https://example.com/", false)]
    [InlineData("*\\*", "a*", true)]
    [InlineData("*\\*", "ab", false)]
    [InlineData("a\\?b", "a?b", true)]
    [InlineData("a\\?b", "axb", false)]
    [InlineData("a\\", "a\\", true)]
    [InlineData("**a**b**", "xxaxxbxx", true)]
    public void UrlGlob_IsMatch(string pattern, string url, bool expected)
    {
        Assert.Equal(expected, Network.UrlGlob.IsMatch(pattern, url));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("127.0.0.1:9222", true)]
    [InlineData("localhost", true)]
    [InlineData("LOCALHOST:80", true)]
    [InlineData("[::1]:9222", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("example.com", false)]
    [InlineData("example.com:9222", false)]
    [InlineData("[example.com]", false)]
    [InlineData("[::1", false)]
    [InlineData("localhost.example.com", false)]
    public void Server_IsAllowedHost(string? host, bool expected)
    {
        Assert.Equal(expected, DevToolsServer.IsAllowedHost(host));
    }

    [Theory]
    [InlineData("""{"id":1,"method":"Browser.getVersion"}""", true, 0)]
    [InlineData("""{"id":2,"method":"Runtime.evaluate","params":{"expression":"1"},"sessionId":"A"}""", true, 0)]
    [InlineData("""{"id":3,"method":"Page.enable","params":null}""", true, 0)]
    [InlineData("""{"method":"Browser.getVersion"}""", false, -32600)]
    [InlineData("""{"id":1.5,"method":"Browser.getVersion"}""", false, -32600)]
    [InlineData("""{"id":1}""", false, -32600)]
    [InlineData("""{"id":1,"method":"A","sessionId":1}""", false, -32600)]
    [InlineData("""{"id":1,"method":"A","params":[]}""", false, -32600)]
    [InlineData("""[1]""", false, -32700)]
    [InlineData("""{"id":""", false, -32700)]
    public void Protocol_ParseMessage(string message, bool isValid, int errorCode)
    {
        var result = Protocol.CdpMessage.TryParse(Encoding.UTF8.GetBytes(message), out var parsed, out _, out var code, out _);

        Assert.Equal(isValid, result);
        Assert.Equal(errorCode, code);
        if (isValid)
        {
            Assert.NotEmpty(parsed.Method);
        }
    }

    [Fact]
    public void Protocol_ParseMessage_InvalidUtf8()
    {
        byte[] message = [.. "{\"id\":3,\"method\":\"Page.ena"u8, 0xEB, .. "ble\"}"u8];

        var result = Protocol.CdpMessage.TryParse(message, out _, out _, out var code, out _);

        Assert.False(result);
        Assert.Equal(-32700, code);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("")]
    [InlineData("<script>alert('x' & \"y\")</script>")]
    [InlineData("\u00E9 \u00FC \u4E2D\u6587 \u00A0 \u2028 \u2029 \uFEFF \U0001F600")]
    [InlineData("\0 \u0001 \b \t \n \f \r \u001F \u007F \\ /")]
    [InlineData("iVBORw0KGgoAAAANSUhEUgAA+/+/==")]
    public void Protocol_SerializeMessage_SameBytesAsToJsonString(string value)
    {
        AssertSameBytes(value);

        // The lone surrogates are built here: the data of a theory would not keep them
        AssertSameBytes("\uD800 lone \uDC00 surrogates \uDBFF" + value);
    }

    private static void AssertSameBytes(string value)
    {
        var message = new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = 1,
            ["result"] = new System.Text.Json.Nodes.JsonObject
            {
                ["data"] = value,
                ["number"] = 1733650000000.5,
                ["negative"] = -0.0,
                ["bool"] = true,
                ["null"] = null,
                ["array"] = new System.Text.Json.Nodes.JsonArray(value, 1, null, new System.Text.Json.Nodes.JsonObject { [value] = value }),
            },
            ["sessionId"] = "8A3F0C1D2E4B5A6978C0D1E2F3A4B5C6",
        };
        AssertSameBytesAsToJsonString(message);

        // The values of a parsed message are JsonElement, which keep their bytes (e.g. the non-ASCII characters not escaped)
        var parsed = System.Text.Json.Nodes.JsonNode.Parse("""{"method":"Runtime.consoleAPICalled","params":{"raw":"é <&> \u00e9 \u003c \ud83d\ude00","n":1.50e3}}""")!;
        ((System.Text.Json.Nodes.JsonObject)parsed["params"]!)["value"] = value;
        AssertSameBytesAsToJsonString(parsed);

        static void AssertSameBytesAsToJsonString(System.Text.Json.Nodes.JsonNode message)
        {
            using var buffer = Protocol.CdpConnection.Serialize(message);
            Assert.Equal(Encoding.UTF8.GetBytes(message.ToJsonString()), buffer.WrittenMemory.ToArray());
        }
    }

    [Fact]
    public void Protocol_ParseMessage_LoneSurrogates()
    {
        var message = """{"id":1,"method":"A\ud800","sessionId":"\udc00\\ud800 \ud83d\ude00","params":{"expression":"\udfff","\ud800":1},"\udfff":0}""";

        var result = Protocol.CdpMessage.TryParse(Encoding.UTF8.GetBytes(message), out var parsed, out _, out _, out _);

        Assert.True(result);
        Assert.Equal("A" + (char)0xD800, parsed.Method);
        Assert.Equal((char)0xDC00 + "\\ud800 " + char.ConvertFromUtf32(0x1F600), parsed.SessionId);
        Assert.Equal(((char)0xDFFF).ToString(), Protocol.JsonExtensions.GetString(parsed.Parameters, "expression"));
    }

    [Fact]
    public void Protocol_SerializeMessage_ParsedValueWithLoneSurrogates()
    {
        // The result of JSON.stringify escapes the lone surrogates: a node parsed from it with JsonNode.Parse throws when it is written
        var value = Protocol.JsonExtensions.ParseNode("""["\udffd",{"\ud800":"\ud83d\ude00 \\ud800 \ud83d"},""" + "\"" + (char)0xDC00 + "\"]");
        var message = new System.Text.Json.Nodes.JsonObject { ["id"] = 1, ["result"] = new System.Text.Json.Nodes.JsonObject { ["value"] = value } };

        using var buffer = Protocol.CdpConnection.Serialize(message);

        Assert.Equal("\"\\" + (char)0xFFFD + "\"", Protocol.JsonExtensions.ReplaceLoneSurrogates("\"\\" + (char)0xD800 + "\""));
        Assert.Equal(Encoding.UTF8.GetBytes(message.ToJsonString()), buffer.WrittenMemory.ToArray());
        Assert.Equal("""{"id":1,"result":{"value":["\uFFFD",{"\uFFFD":"\uD83D\uDE00 \\ud800 \uFFFD"},"\uFFFD"]}}""", Encoding.UTF8.GetString(buffer.WrittenMemory.Span));
    }

    [Fact]
    public void Protocol_SerializeMessage_LargeMessage()
    {
        var data = new byte[3 * 1024 * 1024];
        System.Security.Cryptography.RandomNumberGenerator.Fill(data);
        var message = new System.Text.Json.Nodes.JsonObject { ["id"] = 1, ["result"] = new System.Text.Json.Nodes.JsonObject { ["data"] = Convert.ToBase64String(data) } };

        using var buffer = Protocol.CdpConnection.Serialize(message);

        Assert.Equal(Encoding.UTF8.GetBytes(message.ToJsonString()), buffer.WrittenMemory.ToArray());
    }

    [Theory]
    [InlineData("GET /json/version HTTP/1.1\r\nHost: localhost\r\n\r\n", "GET", "/json/version")]
    [InlineData("GET /json/version?x=1 HTTP/1.1\r\n\r\n", "GET", "/json/version")]
    [InlineData(" sT /\r\n\r\n", null, null)]
    [InlineData("GET  HTTP/1.1\r\n\r\n", null, null)]
    [InlineData("GET /\r\n\r\n", null, null)]
    public async Task Server_ParseHttpRequest(string text, string? method, string? path)
    {
        using var stream = new MemoryStream(Encoding.Latin1.GetBytes(text));

        var request = await Transport.HttpRequest.ReadAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal(method, request?.Method);
        Assert.Equal(path, request?.Path);
    }

    /// <summary>A minimal client of the protocol: it sends a message and returns the response of its id (or the error without id).</summary>
    private sealed class CdpClient(WebSocket webSocket) : IDisposable
    {
        private const int NoId = -1;

        private readonly Dictionary<int, System.Text.Json.JsonElement> _responses = [];
        private byte[] _buffer = new byte[1024 * 1024];
        private int _lastId = 1000;

        /// <summary>Gets the events received so far.</summary>
        public List<System.Text.Json.JsonElement> Events { get; } = [];

        public static async Task<CdpClient> ConnectAsync(Uri endpoint)
        {
#pragma warning disable CA2000 // The returned client disposes it
            var webSocket = new ClientWebSocket();
#pragma warning restore CA2000
            await webSocket.ConnectAsync(endpoint, TestContext.Current.CancellationToken);
            return new CdpClient(webSocket);
        }

        public async Task<System.Text.Json.JsonElement> SendAsync(string message)
        {
            using var request = System.Text.Json.JsonDocument.Parse(message);
            int? id = request.RootElement.TryGetProperty("id", out var idElement) ? idElement.GetInt32() : null;
            await SendTextAsync(message);
            return await ReceiveResponseAsync(id ?? NoId);
        }

        /// <summary>Sends a command without waiting for its response, and returns its id. The parameters are a JSON object.</summary>
        public async Task<int> PostAsync(string? sessionId, string method, string parameters = "{}")
        {
            var id = ++_lastId;
            var session = sessionId is null ? "" : ",\"sessionId\":\"" + sessionId + "\"";
            await SendTextAsync("{\"id\":" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"method\":\"" + method + "\",\"params\":" + parameters + session + "}");
            return id;
        }

        /// <summary>Sends a command, and returns its response (with the <c>result</c> or the <c>error</c>).</summary>
        public async Task<System.Text.Json.JsonElement> CallAsync(string? sessionId, string method, string parameters = "{}") => await ReceiveResponseAsync(await PostAsync(sessionId, method, parameters));

        /// <summary>Evaluates an expression, and returns its value.</summary>
        public async Task<System.Text.Json.JsonElement> EvaluateAsync(string sessionId, string expression)
        {
            var response = await CallAsync(sessionId, "Runtime.evaluate", "{\"returnByValue\":true,\"awaitPromise\":true,\"expression\":" + ToJson(expression) + "}");
            Assert.True(response.TryGetProperty("result", out var result), response.GetRawText());
            Assert.False(result.TryGetProperty("exceptionDetails", out _), response.GetRawText());
            return result.GetProperty("result").TryGetProperty("value", out var value) ? value : default;
        }

        /// <summary>Creates a page, and returns the session attached to it.</summary>
        public async Task<string> AttachToNewPageAsync(string? browserContextId = null) => (await CreatePageAsync(browserContextId)).SessionId;

        public async Task<(string TargetId, string SessionId)> CreatePageAsync(string? browserContextId = null)
        {
            var created = await CallAsync(sessionId: null, "Target.createTarget", browserContextId is null ? """{"url":"about:blank"}""" : "{\"url\":\"about:blank\",\"browserContextId\":\"" + browserContextId + "\"}");
            var targetId = created.GetProperty("result").GetProperty("targetId").GetString()!;
            var attached = await CallAsync(sessionId: null, "Target.attachToTarget", "{\"targetId\":\"" + targetId + "\",\"flatten\":true}");
            return (targetId, attached.GetProperty("result").GetProperty("sessionId").GetString()!);
        }

        /// <summary>Returns the first event received that matches a condition, waiting for it when there is none.</summary>
        public async Task<System.Text.Json.JsonElement> WaitForEventAsync(string method, Func<System.Text.Json.JsonElement, bool>? predicate = null)
        {
            for (var i = 0; ; i++)
            {
                while (i >= Events.Count)
                {
                    await ReceiveAsync();
                }

                if (Events[i].GetProperty("method").GetString() == method && (predicate is null || predicate(Events[i].GetProperty("params"))))
                    return Events[i].GetProperty("params");
            }
        }

        public async Task<System.Text.Json.JsonElement> ReceiveResponseAsync(int id)
        {
            System.Text.Json.JsonElement response;
            while (!_responses.Remove(id, out response))
            {
                await ReceiveAsync();
            }

            return response;
        }

        /// <summary>Sends the close message, without reading the messages of the server.</summary>
        public Task CloseOutputAsync() => webSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, statusDescription: null, TestContext.Current.CancellationToken);

        public static string ToJson(string value) => System.Text.Json.JsonSerializer.Serialize(value);

        private async Task SendTextAsync(string message) => await webSocket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, endOfMessage: true, TestContext.Current.CancellationToken);

        private async Task ReceiveAsync()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(1));
            var length = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (length == _buffer.Length)
                {
                    Array.Resize(ref _buffer, _buffer.Length * 2);
                }

                result = await webSocket.ReceiveAsync(_buffer.AsMemory(length), timeout.Token);
                Assert.NotEqual(WebSocketMessageType.Close, result.MessageType);
                length += result.Count;
            }
            while (!result.EndOfMessage);

            using var message = System.Text.Json.JsonDocument.Parse(_buffer.AsMemory(0, length), new System.Text.Json.JsonDocumentOptions { MaxDepth = 2000 });
            var root = message.RootElement.Clone();
            if (root.TryGetProperty("method", out _))
            {
                Events.Add(root);
            }
            else
            {
                _responses[root.TryGetProperty("id", out var id) ? id.GetInt32() : NoId] = root;
            }
        }

        public void Dispose() => webSocket.Dispose();
    }

    [Fact]
    public async Task EngineThread_ContinuationsOfTheTasksOfTheEventLoopRunOnTheThread()
    {
        // The library completes its asynchronous operations (e.g. the load of a document) from a task of the event loop, then
        // continues with ConfigureAwait(false): the continuation must run on the thread of the event loop, not on the thread pool
        using var engine = new Engine.EngineThread("test");
        var (threadId, eventLoop) = await engine.InvokeAsync(() =>
        {
            var browsingContext = new BrowsingContext(new BrowsingContextOptions());
            engine.AddEventLoop(browsingContext.EventLoop);
            return (Environment.CurrentManagedThreadId, browsingContext.EventLoop);
        });
        var completion = new TaskCompletionSource();
        var continuationThreadId = ContinueAsync(completion.Task);

        eventLoop.QueueTask(completion.SetResult);

        Assert.Equal(threadId, await continuationThreadId.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        static async Task<int> ContinueAsync(Task task)
        {
            await task.ConfigureAwait(false);
            return Environment.CurrentManagedThreadId;
        }
    }

    [Fact]
    public async Task AriaSnapshot()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<h1>Title</h1><button>Go</button>");

        var snapshot = await page.Locator("body").AriaSnapshotAsync();

        Assert.Contains("- heading \"Title\" [level=1]", snapshot, StringComparison.Ordinal);
        Assert.Contains("- button \"Go\"", snapshot, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DragAndDrop()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("""
            <style>body { margin: 0 } div { width: 100px; height: 100px }</style>
            <div id=source draggable=true ondragstart="event.dataTransfer.setData('text/plain', 'moved')"></div>
            <div id=target ondragover="event.preventDefault()" ondrop="event.preventDefault(); document.title = event.dataTransfer.getData('text/plain')"></div>
            """);

        await page.DragAndDropAsync("#source", "#target");

        await Expect(page).ToHaveTitleAsync("moved");
    }

    [Fact]
    public async Task Tap_RequiresHasTouch()
    {
        var (context, page) = await fixture.NewPageAsync(new() { HasTouch = true });
        await using var _ = context;
        await page.SetContentAsync("<button style='width: 100px; height: 50px'>tap</button><script>document.querySelector('button').addEventListener('touchstart', () => document.title = 'touched');</script>");

        await page.Locator("button").TapAsync();

        Assert.Equal("touched", await page.TitleAsync());
    }

    [Fact]
    public async Task Page_CloseAndBeforeUnload()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<button>x</button><script>addEventListener('beforeunload', e => e.preventDefault());</script>");
        await page.ClickAsync("button");
        var dialogs = new List<string>();
        var dismissed = new TaskCompletionSource();
        page.Dialog += async (_, dialog) =>
        {
            dialogs.Add(dialog.Type);
            await dialog.DismissAsync();
            dismissed.TrySetResult();
        };

        // The dialog is shown asynchronously: the test waits for it rather than for a fixed delay
        await page.CloseAsync(new() { RunBeforeUnload = true });
        await dismissed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await page.WaitForTimeoutAsync(100);
        Assert.False(page.IsClosed);
        Assert.Equal(["beforeunload"], dialogs);

        var closed = false;
        page.Close += (_, _) => closed = true;
        await page.CloseAsync();
        Assert.True(page.IsClosed);
        Assert.True(closed);
        Assert.Empty(context.Pages);
    }

    [Fact]
    public async Task WindowOpen_CreatesAPopupAndWindowCloseClosesIt()
    {
        var target = fixture.AddPage("window-open.html", "<title>Opened</title>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<p>opener</p>");

        var popup = await page.RunAndWaitForPopupAsync(() => page.EvaluateAsync($"() => {{ window.popup = window.open('{target}'); }}"));
        Assert.Equal(target, popup.Url); // the popup is reported once its initial navigation commits
        await popup.WaitForLoadStateAsync();
        Assert.Equal("Opened", await popup.TitleAsync());
        Assert.Same(page, await popup.OpenerAsync());

        var closed = new TaskCompletionSource();
        popup.Close += (_, _) => closed.TrySetResult();
        await page.EvaluateAsync("() => window.popup.close()");
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(popup.IsClosed);
    }

    [Fact]
    public async Task WindowOpen_WithoutUrlCreatesAnEmptyPopup()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<p>opener</p>");

        var popup = await page.RunAndWaitForPopupAsync(() => page.EvaluateAsync("() => { window.open(); }"));

        Assert.Equal("about:blank", popup.Url);
        Assert.Same(page, await popup.OpenerAsync());
        Assert.Equal(2, context.Pages.Count);
    }

    [Fact]
    public async Task Context_CloseClosesThePages()
    {
        var context = await fixture.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.SetContentAsync("<p>x</p>");

        await context.CloseAsync();

        Assert.True(page.IsClosed);
        await Assert.ThrowsAnyAsync<PlaywrightException>(() => page.EvaluateAsync("() => 1"));
    }

    [Fact]
    public async Task Offline()
    {
        var url = fixture.AddPage("offline.html", "<p>online</p>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.GotoAsync(url);

        await context.SetOfflineAsync(true);
        Assert.False(await page.EvaluateAsync<bool>("() => navigator.onLine"));
        var exception = await Assert.ThrowsAsync<PlaywrightException>(() => page.GotoAsync(url));
        Assert.Contains("net::ERR_INTERNET_DISCONNECTED", exception.Message, StringComparison.Ordinal);

        await context.SetOfflineAsync(false);
        Assert.True(await page.EvaluateAsync<bool>("() => navigator.onLine"));
    }

    [Fact]
    public async Task HttpCredentials()
    {
        var url = fixture.AddResource("auth.html", request => request.Headers.Any(header => header.Key == "Authorization" && header.Value == "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user:pass")))
            ? new DocumentResource("<title>Authorized</title>") { Headers = [new("Content-Type", "text/html")] }
            : new DocumentResource("denied") { StatusCode = 401, Headers = [new("WWW-Authenticate", "Basic realm=test")] });
        var (context, page) = await fixture.NewPageAsync(new() { HttpCredentials = new() { Username = "user", Password = "pass" } });
        await using var _ = context;

        var response = await page.GotoAsync(url);

        Assert.Equal(200, response?.Status);
        Assert.Equal("Authorized", await page.TitleAsync());
    }

    [Fact]
    public async Task Routes_FallbackToTheContextRoutes()
    {
        var url = fixture.AddPage("fallback.html", "<p>fallback</p>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await context.RouteAsync("**/fallback-data", route => route.FulfillAsync(new() { Body = "from context" }));
        await page.RouteAsync("**/fallback-data", route => route.FallbackAsync());
        await page.GotoAsync(url);

        var text = await page.EvaluateAsync<string>("() => fetch('/fallback-data').then(r => r.text())");

        Assert.Equal("from context", text);
    }

    [Fact]
    public async Task Redirects()
    {
        fixture.AddResource("redirect-from", _ => new DocumentResource("") { StatusCode = 302, Headers = [new("Location", "https://test.local/redirect-to")] });
        var target = fixture.AddPage("redirect-to", "<title>Redirected</title>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;

        var response = await page.GotoAsync("https://test.local/redirect-from");

        Assert.Equal(target, page.Url);
        Assert.Equal(200, response?.Status);
        Assert.Equal("https://test.local/redirect-from", response?.Request.RedirectedFrom?.Url);
    }

    [Fact]
    public async Task Frames_AttachAndDetach()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<p>x</p>");
        var attached = new List<string>();
        var detached = new List<string>();
        page.FrameAttached += (_, frame) => attached.Add(frame.Name);
        page.FrameDetached += (_, frame) => detached.Add(frame.Name);

        await page.EvaluateAsync("() => { const f = document.createElement('iframe'); f.name = 'dyn'; document.body.append(f); }");
        await page.WaitForTimeoutAsync(100);
        Assert.Equal(2, page.Frames.Count);
        await page.EvaluateAsync("() => document.querySelector('iframe').remove()");
        await page.WaitForTimeoutAsync(100);

        // As in Chromium, the name of a frame is known once its document is committed: it is empty when the frame is attached
        Assert.Single(attached);
        Assert.Equal(["dyn"], detached);
        Assert.Single(page.Frames);
    }

    [Fact]
    public async Task WaitForSelector_States()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<p id=a>a</p><script>setTimeout(() => document.getElementById('a').style.display = 'none', 100); setTimeout(() => document.getElementById('a').remove(), 200);</script>");

        await page.Locator("#a").WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        await page.Locator("#a").WaitForAsync(new() { State = WaitForSelectorState.Detached });
        var exception = await Assert.ThrowsAsync<TimeoutException>(() => page.Locator("#never").WaitForAsync(new() { Timeout = 300 }));

        Assert.Contains("300ms", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ElementHandle_Methods()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<style>body { margin: 0 }</style><div id=a style='width: 50px; height: 20px; margin-left: 10px'><span>inner</span></div><input id=b>");
        var element = (await page.QuerySelectorAsync("#a"))!;

        var box = await element.BoundingBoxAsync();
        var span = await element.QuerySelectorAsync("span");
        var spans = await element.QuerySelectorAllAsync("span");
        var input = (await page.QuerySelectorAsync("#b"))!;
        await input.FillAsync("typed");

        Assert.NotNull(box);
        Assert.Equal(10, box.X);
        Assert.Equal(50, box.Width);
        Assert.Equal("inner", await span!.TextContentAsync());
        Assert.Single(spans);
        Assert.True(await element.IsVisibleAsync());
        Assert.Equal("typed", await input.InputValueAsync());
        Assert.Equal("inner", await element.EvalOnSelectorAsync<string>("span", "e => e.textContent"));
        Assert.Equal(page.MainFrame, await element.OwnerFrameAsync());
    }

    [Fact]
    public async Task Request_Response()
    {
        fixture.AddResource("request-response.json", _ => new DocumentResource("[1,2]") { Headers = [new("Content-Type", "application/json"), new("X-Custom", "yes")] });
        var url = fixture.AddPage("request-response.html", "<p>x</p>");
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.GotoAsync(url);

        var request = await page.RunAndWaitForRequestAsync(() => page.EvaluateAsync("() => fetch('/request-response.json')"), "**/request-response.json");
        var response = await request.ResponseAsync();

        Assert.NotNull(response);
        Assert.Equal("yes", await response.HeaderValueAsync("x-custom"));
        Assert.Equal("[1,2]", await response.TextAsync());
        Assert.Equal("fetch", request.ResourceType);
        Assert.Equal(page.MainFrame, request.Frame);
    }

    [Fact]
    public async Task ConsoleMessage_Arguments()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;

        var message = await page.RunAndWaitForConsoleMessageAsync(() => page.EvaluateAsync("() => console.log('value', { a: 1 })"));

        Assert.StartsWith("value ", message.Text, StringComparison.Ordinal);
        Assert.Equal(2, message.Args.Count);
        Assert.Equal(1, await message.Args[1].EvaluateAsync<int>("o => o.a"));
    }

    [Fact]
    public async Task ContentSecurityPolicy_DoesNotBlockTheClients()
    {
        var url = fixture.AddResource("csp.html", _ => new DocumentResource("<p id=a>csp</p><button onclick=\"this.textContent = 'clicked'\">b</button>") { Headers = [new("Content-Type", "text/html"), new("Content-Security-Policy", "script-src 'none'")] });
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.GotoAsync(url);

        Assert.Equal(2, await page.EvaluateAsync<int>("() => 1 + 1"));
        Assert.Equal("csp", await page.Locator("#a").TextContentAsync());
        await Expect(page.Locator("#a")).ToHaveTextAsync("csp");
    }

    [Fact]
    public async Task FileChooser()
    {
        var (context, page) = await fixture.NewPageAsync();
        await using var _ = context;
        await page.SetContentAsync("<input type=file multiple onchange=\"document.title = this.files.length\">");

        var fileChooser = await page.RunAndWaitForFileChooserAsync(() => page.Locator("input").ClickAsync());
        await fileChooser.SetFilesAsync([new FilePayload { Name = "a.txt", MimeType = "text/plain", Buffer = [1] }, new FilePayload { Name = "b.txt", MimeType = "text/plain", Buffer = [2] }]);

        Assert.True(fileChooser.IsMultiple);
        await Expect(page).ToHaveTitleAsync("2");
    }

    [Fact]
    public async Task JavaScriptDisabled()
    {
        var url = fixture.AddPage("no-script.html", "<p id=a>static</p><script>document.getElementById('a').textContent = 'script';</script>");
        var (context, page) = await fixture.NewPageAsync(new() { JavaScriptEnabled = false });
        await using var _ = context;

        await page.GotoAsync(url);

        await Expect(page.Locator("#a")).ToHaveTextAsync("static");
        Assert.Equal("static", await page.Locator("#a").TextContentAsync());
    }
}
