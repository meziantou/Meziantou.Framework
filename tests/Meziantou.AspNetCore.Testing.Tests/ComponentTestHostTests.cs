using Meziantou.AspNetCore.Testing.Components;
using Meziantou.AspNetCore.Testing.Components.JSInterop;
using Meziantou.AspNetCore.Testing.Tests.TestComponents;
using Meziantou.Framework.SnapshotTesting;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Wasm;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using static Meziantou.AspNetCore.Testing.Expectations;

namespace Meziantou.AspNetCore.Testing.Tests;

public sealed class ComponentTestHostTests
{
    [Fact]
    public async Task Counter_ClickIncrementsTheCount()
    {
        #region ComponentTestHost_Counter
        await using var host = new ComponentTestHost();
        var counter = await host.RenderAsync<Counter>(parameters => parameters.Add(c => c.IncrementAmount, 2));

        // A real click: the pointer moves to the center of the button, the hit testing finds the button
        await counter.Find("button").ClickAsync();
        await counter.GetByRole("button", "Click me").ClickAsync();

        Assert.Equal("Current count: 4", counter.GetByRole("status").TextContent);
        Assert.Equal("""
            <p role="status">Current count: 4</p>
            <button class="btn">Click me</button>
            """, counter.Markup);
        #endregion
    }

    [Fact]
    public async Task ConfigureBrowsingContext_ChangesTheOptions()
    {
        var clipboard = new FakeClipboard();
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            ConfigureBrowsingContext = options => options with { UserAgent = "TestBrowser/1.0", Clipboard = clipboard },
        });
        await using var otherHost = new ComponentTestHost();

        Assert.Equal("TestBrowser/1.0", host.BrowsingContext.Window.Navigator.UserAgent);
        Assert.Same(clipboard, host.BrowsingContext.Options.Clipboard);
        Assert.Null(otherHost.BrowsingContext.Options.Clipboard);
    }

    [Fact]
    public void ConfigureBrowsingContext_CannotReplaceTheScriptEngine()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = true,
            ConfigureBrowsingContext = options => options with { ScriptEngine = null },
        }));
        Assert.Contains("cannot replace the DocumentLoader or the ScriptEngine", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TimeProvider_IsTheClockOfTheDates()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero));
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = true,
            TimeProvider = clock,
            HostPage = "<!DOCTYPE html><html><head><script>document.title = new Date().toISOString();</script></head><body></body></html>",
        });

        Assert.Equal("2026-01-10T12:00:00.000Z", host.Document.Title);
    }

    [Fact]
    public async Task WebAssemblyRuntime_RunsTheModulesOfThePage()
    {
        using var runtime = new WasmWebAssemblyRuntime();
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = true,
            WebAssemblyRuntime = runtime,
            HostPage = "<!DOCTYPE html><html><head><script>document.title = typeof WebAssembly.instantiate + ' ' + WebAssembly.validate(new Uint8Array([0, 97, 115, 109, 1, 0, 0, 0]));</script></head><body></body></html>",
        });
        await using var otherHost = new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = true,
            HostPage = "<!DOCTYPE html><html><head><script>document.title = typeof WebAssembly;</script></head><body></body></html>",
        });

        Assert.Equal("function true", host.Document.Title);
        Assert.Same(runtime, host.BrowsingContext.Options.WebAssemblyRuntime);
        Assert.Equal("undefined", otherHost.Document.Title);
    }

    [Fact]
    public async Task Counter_RenderCountAndSetParameters()
    {
        await using var host = new ComponentTestHost();
        var counter = await host.RenderAsync<Counter>();
        Assert.Equal(1, counter.RenderCount);

        await counter.SetParametersAsync(parameters => parameters.Add(c => c.IncrementAmount, 10));
        await counter.Find("button").ClickAsync();

        Assert.Equal("Current count: 10", counter.Find("p").TextContent);
        Assert.Equal(3, counter.RenderCount);
    }

    [Fact]
    public async Task TodoList_TypeAndKeyedReorder()
    {
        await using var host = new ComponentTestHost();
        var todo = await host.RenderAsync<TodoList>(parameters => parameters.Add(c => c.Items, ["a", "b", "c"]));
        var firstItem = todo.FindAll("li")[0];

        await todo.Find("#new-item").TypeAsync("d");
        await host.Input.PressAsync("Enter");
        Assert.Equal(["a", "b", "c", "d"], todo.FindAll("li span").Select(span => span.TextContent));
        Assert.Equal("", todo.Find<HtmlInputElement>("#new-item").Value);

        // @key moves the existing elements
        await todo.GetByRole("button", "Reverse").ClickAsync();
        Assert.Equal(["d", "c", "b", "a"], todo.FindAll("li span").Select(span => span.TextContent));
        Assert.Same(firstItem, todo.FindAll("li")[3]);

        await todo.GetByRole("button", "Remove c").ClickAsync();
        Assert.Equal(["d", "b", "a"], todo.FindAll("li span").Select(span => span.TextContent));
    }

    [Fact]
    public async Task AsyncLoader_RenderShowsTheFirstRenderAndRenderAsyncWaits()
    {
        #region ComponentTestHost_Wait
        await using var host = new ComponentTestHost();
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loader = host.Render<AsyncLoader>(parameters => parameters.Add(c => c.Load, () => completion.Task));
        Assert.Equal("Loading...", loader.Find("p").TextContent);

        // The assertion runs the event loop until the component renders the data
        completion.SetResult("Loaded");
        await Expect(loader.Locator(".data")).ToHaveTextAsync("Loaded");
        #endregion

        var loader2 = await host.RenderAsync<AsyncLoader>(parameters => parameters.Add(c => c.Load, async () =>
        {
            await Task.Delay(10);
            return "Delayed";
        }));
        Assert.Equal("Delayed", loader2.Find(".data").TextContent);
    }

    [Fact]
    public async Task InputEvents_PointerTouchWheelKeyboard()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync<InputEvents>();
        var area = component.Find("#area");

        await area.HoverAsync();
        await area.ClickAsync(new ClickOptions { Position = new ElementPosition(10, 20) });
        await area.TapAsync();
        await host.Input.WheelAsync(area, 0, 50);
        await host.Input.RightClickAsync(area);
        await component.Find("#keys").TypeAsync("a");
        await host.Input.PressAsync("b", "Control");

        Assert.Equal("mouseover,pointerdown:mouse:10:20,pointerdown:touch:100:50,touchstart:1,wheel:50,pointerdown:mouse:100:50,contextmenu:2,keydown:a:False,keydown:Control:True,keydown:b:True", component.Find("#log").TextContent);
    }

    [Fact]
    public async Task Overlay_CoveredElementCannotBeClicked()
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions { DefaultTimeout = TimeSpan.FromMilliseconds(200) });
        var component = await host.RenderAsync<Overlay>();

        var exception = await Assert.ThrowsAsync<ElementNotInteractableException>(() => component.Find("#covered").ClickAsync());
        Assert.Contains("<div id=\"overlay\"> receives the input", exception.Message);

        await component.Find("#overlay").ClickAsync();
        await component.Find("#covered").ClickAsync();
        Assert.True(component.Instance.Clicked);
    }

    [Fact]
    public async Task PersonForm_BindValidateAndSubmit()
    {
        #region ComponentTestHost_Forms
        await using var host = new ComponentTestHost();
        var form = await host.RenderAsync<PersonForm>();

        await form.GetByRole("button", "Save").ClickAsync();
        Assert.False(form.Instance.Submitted);
        Assert.Equal("The Name field is required.", form.Find(".validation-message").TextContent);

        await form.GetByLabel("Name").FillAsync("Ada");
        await form.GetByLabel("Subscribe").CheckAsync();
        await form.GetByLabel("Country").SelectOptionAsync("fr");
        await form.GetByRole("button", "Save").ClickAsync();

        Assert.True(form.Instance.Submitted);
        Assert.Equal("Ada", form.Instance.Person.Name);
        Assert.True(form.Instance.Person.Subscribe);
        Assert.Equal("fr", form.Instance.Person.Country);
        // The snapshot shows the state of the field: Blazor sets the value as a property, not as an attribute
        Assert.Equal("""<input id="name" name="Person.Name" class="modified valid" value="Ada">""", form.GetByLabel("Name").GetMarkup());
        #endregion
    }

    [Fact]
    public async Task JSInterop_MockedCallsAndBuiltInFocus()
    {
        #region ComponentTestHost_JSInterop
        await using var host = new ComponentTestHost();
        host.JSInterop.Setup("getGreeting", invocation => "Hello " + invocation.Arguments[1]);
        var component = await host.RenderAsync<FocusInput>();

        await component.GetByRole("button", "Focus").ClickAsync();
        Assert.Same(component.Find("#focus-target"), host.Document.ActiveElement);

        await component.GetByRole("button", "Call JS").ClickAsync();
        Assert.Equal("Hello Ada", component.Find("#result").TextContent);

        var invocation = Assert.Single(host.JSInterop.GetInvocations("getGreeting"));
        Assert.Same(component.Find("#focus-target"), host.GetElement((ElementReference)invocation.Arguments[0]!));
        #endregion
    }

    [Fact]
    public async Task JSInterop_StrictModeThrows()
    {
        await using var host = new ComponentTestHost();
        host.JSInterop.Mode = JSInteropMode.Strict;
        var component = await host.RenderAsync<FocusInput>();

        var exception = await Assert.ThrowsAsync<ComponentException>(() => component.GetByRole("button", "Call JS").ClickAsync());
        Assert.IsType<UnplannedJSInvocationException>(exception.InnerException);
    }

    [Fact]
    public async Task JSInterop_ConfirmShowsADialogOfThePage()
    {
        #region ComponentTestHost_Dialogs
        // The calls of the components to confirm() go to the window of the page
        await using var host = new ComponentTestHost(new ComponentTestHostOptions { EnableJavaScript = true });
        var component = await host.RenderAsync<DeleteButton>();

        host.Dialogs.AcceptNext();
        await component.GetByRole("button", "Delete").ClickAsync();

        Assert.Equal("Deleted", component.Find("#status").TextContent);
        Assert.Equal("Delete the item?", Assert.Single(host.Dialogs.History).Message);
        #endregion

        // Without answer, the strict mode fails the click
        await Assert.ThrowsAsync<UnexpectedDialogException>(() => component.GetByRole("button", "Delete").ClickAsync());
        Assert.Equal("Kept", component.Find("#status").TextContent);
    }

    [Fact]
    public async Task JSInterop_CallsTheScriptsOfThePage()
    {
        #region ComponentTestHost_PageJavaScript
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = true,
            HostPage = """
                <!DOCTYPE html>
                <html>
                <head>
                <script>
                  window.getGreeting = async (element, name) => element.id + ': Hello ' + name;
                </script>
                </head>
                <body></body>
                </html>
                """,
        });
        var component = await host.RenderAsync<FocusInput>();

        await component.GetByRole("button", "Call JS").ClickAsync();
        Assert.Equal("focus-target: Hello Ada", component.Find("#result").TextContent);
        #endregion
    }

    public static TheoryData<bool> JavaScriptModes => new(false, true);

    private static Task WaitForItemInViewportAsync<TComponent>(ComponentTestHost host, RenderedComponent<TComponent> component, string text)
        where TComponent : IComponent
        => host.WaitForAsync(() => component.FindAll(".item").SingleOrDefault(item => item.TextContent == text) is { } item
            && host.Document.ElementFromPoint(10, item.GetBoundingClientRect().Top + 5) is { } element && item.Contains(element));

    private static void SelectFiles(HtmlInputElement input, IEnumerable<Framework.WebPlatform.Dom.FileApi.File> files)
    {
        var data = new Framework.WebPlatform.Dom.DataTransfer();
        foreach (var file in files)
        {
            data.Items.Add(file);
        }

        input.Files = data.Files;
        input.DispatchEvent(new Event("change", new EventInit { Bubbles = true }));
    }

    [Theory]
    [MemberData(nameof(JavaScriptModes))]
    public async Task Virtualize_RendersTheItemsOfTheViewport(bool enableJavaScript)
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions { EnableJavaScript = enableJavaScript });
        var component = await host.RenderAsync<VirtualList>();
        var list = (HtmlElement)component.Find("#list");

        // The viewport shows 10 items. The observer adds a margin of 50px before and after
        await WaitForItemInViewportAsync(host, component, "Item 0");
        Assert.Equal("Item 0", component.FindAll(".item")[0].TextContent);
        Assert.InRange(component.FindAll(".item").Count, 10, 30);
        Assert.InRange(list.ScrollHeight, 29_900, 30_100);

        await component.Host.Input.WheelAsync(list, 0, 6000);
        await WaitForItemInViewportAsync(host, component, "Item 200");
        Assert.InRange(component.FindAll(".item").Count, 10, 30);

        await host.InvokeAsync(() => list.ScrollTop = list.ScrollHeight);
        await WaitForItemInViewportAsync(host, component, "Item 999");

        await host.InvokeAsync(() => list.ScrollTop = 0);
        await WaitForItemInViewportAsync(host, component, "Item 0");
    }

    [Theory]
    [MemberData(nameof(JavaScriptModes))]
    public async Task Virtualize_LoadsTheRowsOfATable(bool enableJavaScript)
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions { EnableJavaScript = enableJavaScript });
        var component = await host.RenderAsync<VirtualTable>();
        await Expect(component.GetByText("Row 0", exact: true)).ToBeVisibleAsync();
        Assert.InRange(component.FindAll(".item").Count, 36, 80);

        var viewport = (HtmlElement)host.Document.DocumentElement!;
        await host.InvokeAsync(() => viewport.ScrollTop = viewport.ScrollHeight);
        await WaitForItemInViewportAsync(host, component, "Row 499");

        await component.SetParametersAsync(parameters => parameters.Add(c => c.Count, 3));
        await host.InvokeAsync(component.Instance.RefreshAsync);
        await component.SetParametersAsync(parameters => parameters.Add(c => c.Count, 3));
        await Expect(component.Locator(".item")).ToHaveCountAsync(3);
    }

    [Fact]
    public async Task Virtualize_TheFirstItemsAreRenderedOnceThePageIsIdle()
    {
        // The next frame comes up to 16ms later: render several times, as the first renders are slower
        for (var i = 0; i < 10; i++)
        {
            await using var host = new ComponentTestHost();
            var component = await host.RenderAsync<VirtualList>();
            Assert.InRange(component.FindAll(".item").Count, 10, 30);
        }
    }

    [Fact]
    public async Task Virtualize_TheFirstItemsWaitForTheClockOfTheTest()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        await using var host = new ComponentTestHost(new ComponentTestHostOptions { TimeProvider = clock });
        var component = await host.RenderAsync<VirtualList>();
        Assert.Empty(component.FindAll(".item"));

        // The component can need several frames
        for (var i = 0; i < 10; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(20));
            await host.WaitForIdleAsync();
        }

        await Expect(component.GetByText("Item 0", exact: true)).ToBeVisibleAsync();
    }

#if NET11_0_OR_GREATER
    [Theory]
    [InlineData(500)]
    [InlineData(999)]
    [InlineData(3)]
    public async Task Virtualize_ScrollsToAnItem(int index)
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions { HostPage = "<!DOCTYPE html><html><body style='margin: 0'></body></html>" });
        var component = await RenderVirtualizeAsync(host, [.. Enumerable.Range(0, 1000)]);

        await host.InvokeAsync(() => component.Instance.ScrollToItemAsync(index));
        await WaitForItemInViewportAsync(host, component, $"Item {index}");

        // The viewport is full: the last items cannot be at its start
        var item = component.FindAll(".item").Single(item => item.TextContent == $"Item {index}");
        Assert.InRange(item.GetBoundingClientRect().Top, 0, index is 999 ? 700 : 1);
        Assert.InRange(component.FindAll(".item")[^1].GetBoundingClientRect().Bottom, 719, double.MaxValue);
        Assert.InRange(component.FindAll(".item")[0].GetBoundingClientRect().Top, double.MinValue, 1);
    }

    [Fact]
    public async Task Virtualize_StartsAtTheInitialItem()
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions { HostPage = "<!DOCTYPE html><html><body style='margin: 0'></body></html>" });
        var component = await RenderVirtualizeAsync(host, [.. Enumerable.Range(0, 1000)], parameters => parameters.Add(c => c.InitialItemIndex, 400));

        await WaitForItemInViewportAsync(host, component, "Item 400");
        Assert.InRange(component.FindAll(".item").Single(item => item.TextContent == "Item 400").GetBoundingClientRect().Top, 0, 1);
    }

    [Fact]
    public async Task Virtualize_StaysAtTheEndWhenItemsAreAdded()
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions { HostPage = "<!DOCTYPE html><html><body style='margin: 0'></body></html>" });
        List<int> items = [.. Enumerable.Range(0, 1000)];
        var component = await RenderVirtualizeAsync(host, items, parameters => parameters.Add(c => c.AnchorMode, Microsoft.AspNetCore.Components.Web.Virtualization.VirtualizeAnchorMode.End));
        await WaitForItemInViewportAsync(host, component, "Item 999");

        items.AddRange(Enumerable.Range(1000, 5));
        await component.SetParametersAsync(parameters => parameters.Add(c => c.Items, items));
        await WaitForItemInViewportAsync(host, component, "Item 1004");

        // The list does not move anymore when the user looks at other items
        var viewport = (HtmlElement)host.Document.DocumentElement!;
        await host.InvokeAsync(() => viewport.ScrollTop = 9000);
        await WaitForItemInViewportAsync(host, component, "Item 305");
        items.Add(1005);
        await component.SetParametersAsync(parameters => parameters.Add(c => c.Items, items));
        await WaitForItemInViewportAsync(host, component, "Item 305");
    }

    [Fact]
    public async Task Virtualize_KeepsThePositionWhenItemsAreInsertedBefore()
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions { HostPage = "<!DOCTYPE html><html><body style='margin: 0'></body></html>" });
        List<int> items = [.. Enumerable.Range(0, 1000)];
        var component = await RenderVirtualizeAsync(host, items, parameters => parameters.Add(c => c.AnchorMode, Microsoft.AspNetCore.Components.Web.Virtualization.VirtualizeAnchorMode.None));
        var viewport = (HtmlElement)host.Document.DocumentElement!;
        await host.InvokeAsync(() => viewport.ScrollTop = 9000);
        await WaitForItemInViewportAsync(host, component, "Item 305");
        var top = GetTop();

        items.InsertRange(0, Enumerable.Range(-10, 10));
        await component.SetParametersAsync(parameters => parameters.Add(c => c.Items, items));
        await WaitForItemInViewportAsync(host, component, "Item 305");
        Assert.Equal(top, GetTop(), tolerance: 1);

        double GetTop() => component.FindAll(".item").Single(item => item.TextContent == "Item 305").GetBoundingClientRect().Top;
    }

    private static Task<RenderedComponent<Microsoft.AspNetCore.Components.Web.Virtualization.Virtualize<int>>> RenderVirtualizeAsync(ComponentTestHost host, List<int> items, Action<ComponentParameterCollectionBuilder<Microsoft.AspNetCore.Components.Web.Virtualization.Virtualize<int>>>? configure = null)
        => host.RenderAsync<Microsoft.AspNetCore.Components.Web.Virtualization.Virtualize<int>>(parameters =>
        {
            parameters.Add(c => c.Items, items);
            parameters.Add(c => c.ItemSize, 30);
            parameters.Add(c => c.ItemContent, item => builder => builder.AddMarkupContent(0, $"<div class='item' style='height: 30px'>Item {item}</div>"));
            configure?.Invoke(parameters);
        });
#endif

    [Theory]
    [MemberData(nameof(JavaScriptModes))]
    public async Task InputFile_GivesTheFilesToTheComponent(bool enableJavaScript)
    {
        var date = new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);
        var files = new List<Framework.WebPlatform.Dom.FileApi.File>
        {
            new(["first"], "a.txt", new() { Type = "text/plain", LastModified = date.ToUnixTimeMilliseconds() }),
            new(["second"], "b.md", new() { Type = "text/markdown", LastModified = date.AddDays(1).ToUnixTimeMilliseconds() }),
        };
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = enableJavaScript,
            ConfigureBrowsingContext = options => options with { ShowFilePicker = (_, input) => SelectFiles(input, files) },
        });
        var component = await host.RenderAsync<Upload>();

        await component.Locator("#upload").ClickAsync();
        Assert.Equal("a.txt|text/plain|2026-01-10|first\nb.md|text/markdown|2026-01-11|second", component.Find("#files").TextContent);

        // The same files can be selected again
        files.RemoveAt(0);
        await component.Locator("#upload").ClickAsync();
        Assert.Equal("b.md|text/markdown|2026-01-11|second", component.Find("#files").TextContent);

        await component.SetParametersAsync(parameters => parameters.Add(c => c.MaxAllowedSize, 3));
        var exception = await Assert.ThrowsAsync<ComponentException>(() => component.Locator("#upload").ClickAsync());
        Assert.IsType<IOException>(exception.InnerException);
    }

    [Fact]
    public async Task InputFile_Usage()
    {
        #region ComponentTestHost_InputFile
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            ConfigureBrowsingContext = options => options with
            {
                // The user selects a file in the file picker
                ShowFilePicker = (_, input) =>
                {
                    var selection = new Meziantou.Framework.WebPlatform.Dom.DataTransfer();
                    selection.Items.Add(new Meziantou.Framework.WebPlatform.Dom.FileApi.File(["Hello"], "hello.txt", new() { Type = "text/plain", LastModified = 0 }));
                    input.Files = selection.Files;
                    input.DispatchEvent(new Event("change", new EventInit { Bubbles = true }));
                },
            },
        });
        var component = await host.RenderAsync<Upload>();

        await component.Locator("#upload").ClickAsync();
        Assert.Equal("hello.txt|text/plain|1970-01-01|Hello", component.Find("#files").TextContent);
        #endregion
    }

    [Fact]
    public async Task InputFile_ResizesTheImages()
    {
        var files = new List<Framework.WebPlatform.Dom.FileApi.File>();
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            ConfigureBrowsingContext = options => options with { ShowFilePicker = (_, input) => SelectFiles(input, files) },
        });
        var component = await host.RenderAsync<Upload>(parameters => parameters.Add(c => c.Resize, true));

        var canvas = (HtmlCanvasElement)host.Document.CreateElement("canvas");
        canvas.Width = 40;
        canvas.Height = 20;
        Framework.WebPlatform.Dom.FileApi.Blob? image = null;
        await host.InvokeAsync(() => canvas.ToBlob(blob => image = blob));
        await host.WaitForAsync(() => image is not null);
        files.Add(new Framework.WebPlatform.Dom.FileApi.File([image!], "image.png", new() { Type = "image/png", LastModified = 0 }));

        await component.Locator("#upload").ClickAsync();
        Assert.Equal("image.png|image/png|1970-01-01|10x5", component.Find("#files").TextContent);

        // A side of the resized image is rounded to 0: as in a browser, the component gets a file without content
        canvas.Width = 1000;
        canvas.Height = 1;
        image = null;
        await host.InvokeAsync(() => canvas.ToBlob(blob => image = blob));
        await host.WaitForAsync(() => image is not null);
        files[0] = new Framework.WebPlatform.Dom.FileApi.File([image!], "thin.jpg", new() { Type = "image/png", LastModified = 0 });
        await component.Locator("#upload").ClickAsync();
        Assert.Equal("thin.jpg|image/png|1970-01-01|empty", component.Find("#files").TextContent);

        files[0] = new Framework.WebPlatform.Dom.FileApi.File(["text"], "invalid.png");
        var exception = await Assert.ThrowsAsync<ComponentException>(() => component.Locator("#upload").ClickAsync());
        Assert.Contains("'invalid.png' is not an image", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(JavaScriptModes))]
    public async Task HeadOutlet_ReplacesTheTitleOfThePage(bool enableJavaScript)
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = enableJavaScript,
            HostPage = "<!DOCTYPE html><html><head><title>Host page</title></head><body></body></html>",
        });
        _ = await host.RenderAsync<HeadOutlet>(options: new RenderOptions { Container = host.Document.Head! });
        Assert.Equal("", host.Document.Title);

        var page = await host.RenderAsync<TitlePage>(parameters => parameters.Add(c => c.Title, "Component"));
        Assert.Equal("Component", host.Document.Title);
        Assert.Equal("A page", host.Document.QuerySelector("meta[name=description]")?.GetAttribute("content"));
        await page.SetParametersAsync(parameters => parameters.Add(c => c.Title, "Changed"));
        Assert.Equal("Changed", host.Document.Title);
    }

    [Fact]
    public async Task HeadOutlet_KeepsTheTitleOfThePageUntilAComponentSetsOne()
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            HostPage = "<!DOCTYPE html><html><head><title>Host page</title></head><body><div id=outlet></div><main></main></body></html>",
        });
        _ = await host.RenderAsync<HeadOutlet>(options: new RenderOptions { ContainerSelector = "#outlet" });
        Assert.Equal("Host page", host.Document.Title);
        Assert.Empty(host.Document.Head!.GetElementsByTagName("title"));

        var page = await host.RenderAsync<TitlePage>(parameters => parameters.Add(c => c.Title, "Component"), new RenderOptions { ContainerSelector = "main" });
        Assert.Equal("Component", host.Document.Title);
        await page.SetParametersAsync(parameters => parameters.Add(c => c.Title, null));
        Assert.Equal("Host page", host.Document.Title);
    }

    [Fact]
    public async Task JSInterop_TransfersByteArraysAndStreams()
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = true,
            HostPage = """
                <!DOCTYPE html>
                <html>
                <head>
                <script>
                  const assembly = 'Meziantou.AspNetCore.Testing.Tests';
                  window.increment = bytes => { if (!(bytes instanceof Uint8Array)) throw new Error('not an array'); return bytes.map(value => value + 1); };
                  window.wrap = bytes => ({ first: bytes, second: new Uint8Array([9]) });
                  window.reverse = bytes => DotNet.invokeMethodAsync(assembly, 'Reverse', bytes, new Uint8Array([7]));
                  window.readStream = async stream => new TextDecoder().decode(await stream.arrayBuffer());
                  window.readChunks = async stream => { let text = ''; for await (const chunk of await stream.stream()) text += new TextDecoder().decode(chunk); return text; };
                  window.getBlob = () => new Blob(['a blob']);
                  window.getView = () => new Uint8Array(new Uint8Array([1, 2, 3, 4]).buffer, 1, 2);
                  window.sendStream = () => DotNet.invokeMethodAsync(assembly, 'ReadStreamAsync', DotNet.createJSStreamReference(new Blob(['sent'])));
                  window.sendObject = () => DotNet.invokeMethodAsync(assembly, 'CallBackAsync', DotNet.createJSObjectReference({ getName: () => 'the object' }));
                </script>
                </head>
                <body></body>
                </html>
                """,
        });
        var runtime = (await host.RenderAsync<JSInteropProbe>()).Instance.Runtime;
        await host.InvokeAsync(async () =>
        {
            Assert.Equal([2, 3, 0], await runtime.InvokeAsync<byte[]>("increment", new byte[] { 1, 2, 255 }));
            Assert.Empty(await runtime.InvokeAsync<byte[]>("increment", Array.Empty<byte>()));
            var pair = await runtime.InvokeAsync<Dictionary<string, byte[]>>("wrap", new byte[] { 1 });
            Assert.Equal([1], pair["first"]);
            Assert.Equal([9], pair["second"]);
            Assert.Equal([3, 2, 1, 7], await runtime.InvokeAsync<byte[]>("reverse", new byte[] { 1, 2, 3 }));

            var stream = new MemoryStream("content"u8.ToArray());
            Assert.Equal("content", await runtime.InvokeAsync<string>("readStream", new DotNetStreamReference(stream)));
            Assert.False(stream.CanRead);
            stream = new MemoryStream("content"u8.ToArray());
            Assert.Equal("content", await runtime.InvokeAsync<string>("readChunks", new DotNetStreamReference(stream, leaveOpen: true)));
            Assert.True(stream.CanRead);

            await using var blob = await runtime.InvokeAsync<IJSStreamReference>("getBlob");
            Assert.Equal(6, blob.Length);
            using var reader = new StreamReader(await blob.OpenReadStreamAsync());
            Assert.Equal("a blob", await reader.ReadToEndAsync());
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => blob.OpenReadStreamAsync(maxAllowedSize: 3).AsTask());

            await using var view = await runtime.InvokeAsync<IJSStreamReference>("getView");
            using var viewContent = new MemoryStream();
            await (await view.OpenReadStreamAsync()).CopyToAsync(viewContent);
            Assert.Equal([2, 3], viewContent.ToArray());

            Assert.Equal("sent", await runtime.InvokeAsync<string>("sendStream"));
            Assert.Equal("the object", await runtime.InvokeAsync<string>("sendObject"));
        });
    }

    [Fact]
    public async Task JSInterop_PropertiesAndConstructorsOfThePage()
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = true,
            HostPage = """
                <!DOCTYPE html>
                <html>
                <head>
                <script>
                  window.Cat = class { constructor(name) { this.name = name; } get upper() { return this.name.toUpperCase(); } speak(text) { return this.name + ': ' + text; } };
                  window.nothing = () => null;
                </script>
                </head>
                <body></body>
                </html>
                """,
        });
        var runtime = (await host.RenderAsync<JSInteropProbe>()).Instance.Runtime;
        await host.InvokeAsync(async () =>
        {
            await runtime.SetValueAsync("document.title", "New title");
            Assert.Equal("New title", await runtime.GetValueAsync<string>("document.title"));

            await using var cat = await runtime.InvokeConstructorAsync("Cat", ["Tom"]);
            Assert.Equal("Tom: hi", await cat.InvokeAsync<string>("speak", ["hi"]));
            await cat.SetValueAsync("name", "Max");
            Assert.Equal("MAX", await cat.GetValueAsync<string>("upper"));
            await cat.SetValueAsync("age", 3);
            Assert.Equal(3, await cat.GetValueAsync<int>("age"));
            await cat.SetValueAsync("isHungry", true);
            Assert.True(await cat.GetValueAsync<bool>("isHungry"));
            await cat.SetValueAsync<int?>("age", null);
            Assert.Null(await cat.GetValueAsync<int?>("age"));
            await runtime.SetValueAsync("catAge", 4.5);
            Assert.Equal(4.5, await runtime.GetValueAsync<double>("catAge"));
            await cat.SetValueAsync("friend", cat);
            Assert.Equal("Max", await cat.GetValueAsync<string>("friend.name"));
            await cat.SetValueAsync("photo", new byte[] { 1, 2 });
            Assert.Equal([1, 2], await cat.GetValueAsync<byte[]>("photo"));
            Assert.Equal("Max: ok", await runtime.InvokeAsync<string>("Cat.prototype.speak.call", cat, "ok"));
            Assert.Contains("is not writable", (await Assert.ThrowsAsync<JSException>(() => cat.SetValueAsync("upper", "x").AsTask())).Message, StringComparison.Ordinal);
            Assert.Contains("is not defined", (await Assert.ThrowsAsync<JSException>(() => cat.GetValueAsync<string>("missing").AsTask())).Message, StringComparison.Ordinal);
            Assert.Null(await runtime.InvokeAsync<IJSObjectReference?>("nothing"));

            // The calls to the objects are recorded with the object
            var speak = Assert.Single(host.JSInterop.GetInvocations("speak"));
            Assert.Same(cat, speak.Target);
            Assert.Equal(["hi"], speak.Arguments);
            Assert.Equal([JSCallType.SetValue, JSCallType.SetValue, JSCallType.GetValue, JSCallType.GetValue], host.JSInterop.Invocations.Where(invocation => ReferenceEquals(invocation.Target, cat) && invocation.Identifier is "name" or "upper" or "missing").OrderByDescending(invocation => invocation.CallType).Select(invocation => invocation.CallType));
            Assert.Equal(JSCallType.ConstructorCall, Assert.Single(host.JSInterop.GetInvocations("Cat")).CallType);
        });
    }

    [Fact]
    public async Task JSInterop_SetupOfPropertiesAndConstructors()
    {
        await using var host = new ComponentTestHost();
        var values = new List<object?>();
        host.JSInterop.Setup("document.title", invocation =>
        {
            if (invocation.CallType is JSCallType.SetValue)
            {
                values.Add(invocation.Arguments[0]);
            }

            return "title";
        });
        var runtime = (await host.RenderAsync<JSInteropProbe>()).Instance.Runtime;
        await host.InvokeAsync(async () =>
        {
            Assert.Equal("title", await runtime.GetValueAsync<string>("document.title"));
            await runtime.SetValueAsync("document.title", 42);
            Assert.Equal([42], values);
            Assert.Equal(0, await runtime.GetValueAsync<int>("missing"));
            Assert.Null(await runtime.InvokeConstructorAsync("Missing", []));

            host.JSInterop.Mode = JSInteropMode.Strict;
            await Assert.ThrowsAsync<UnplannedJSInvocationException>(() => runtime.GetValueAsync<int>("missing").AsTask());
            await Assert.ThrowsAsync<UnplannedJSInvocationException>(() => runtime.SetValueAsync("missing", 1).AsTask());
            await Assert.ThrowsAsync<UnplannedJSInvocationException>(() => runtime.InvokeConstructorAsync("Missing", []).AsTask());
        });
    }

    [Fact]
    public async Task JSInterop_TheHelperScriptIsEvaluatedOncePerDocument()
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = true,
            HostPage = "<!DOCTYPE html><html><head><script>window.add = (a, b) => a + b; window.slow = () => DotNet.invokeMethodAsync('Meziantou.AspNetCore.Testing.Tests', 'SlowAsync').then(value => document.title = value);</script></head><body></body></html>",
        });
        var runtime = (await host.RenderAsync<JSInteropProbe>()).Instance.Runtime;
        await host.InvokeAsync(async () =>
        {
            Assert.Equal(3, await runtime.InvokeAsync<int>("add", 1, 2));

            // The script is not evaluated again: it would read these properties
            await runtime.InvokeVoidAsync("eval", "globalThis.__mfBlazor = undefined");
            Assert.Equal(5, await runtime.InvokeAsync<int>("add", 2, 3));
        });

        // The host does not wait for the .NET method that a script calls
        await host.InvokeAsync(async () => await runtime.InvokeVoidAsync("eval", "slow(); 0"));
        await host.WaitForAsync(() => host.Document.Title is "done");

        await host.InvokeAsync(() =>
        {
            host.BrowsingContext.Navigate("http://localhost/other", _ => "<!DOCTYPE html><script>window.add = (a, b) => a * b;</script>");
        });
        await host.InvokeAsync(async () => Assert.Equal(42, await runtime.InvokeAsync<int>("add", 6, 7)));
    }

    [Fact]
    public async Task LongRunningComponent_IsNotWaitedFor()
    {
        #region ComponentTestHost_LongRunningComponent
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            // The clock renders the time in a loop: its OnInitializedAsync method never completes
            IsLongRunningComponent = component => component is Clock,
        });
        var clock = await host.RenderAsync<Clock>();

        await Expect(clock.Locator("#ticks")).ToHaveTextAsync("3");
        await clock.GetByRole("textbox").FillAsync("hello");
        await clock.GetByRole("button", "Save").ClickAsync();
        Assert.Equal("Saved hello", clock.Find("#status").TextContent);
        #endregion
    }

    [Fact]
    public async Task LongRunningComponent_IsNamedByTheTimeout()
    {
        var host = new ComponentTestHost(new ComponentTestHostOptions { DefaultTimeout = TimeSpan.FromMilliseconds(500) });
        var exception = await Assert.ThrowsAsync<TimeoutException>(() => host.RenderAsync<Clock>());
        Assert.Contains("Clock", exception.Message, StringComparison.Ordinal);
        Assert.Contains("IsLongRunningComponent", exception.Message, StringComparison.Ordinal);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task Focus_SvgElements()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync<SvgFocus>();
        await host.InvokeAsync(async () => await component.Instance.Focusable.FocusAsync());
        Assert.Same(component.Find("#focusable"), host.Document.ActiveElement);

        var exception = await Assert.ThrowsAsync<JSException>(() => host.InvokeAsync(async () => await component.Instance.NotFocusable.FocusAsync()));
        Assert.Contains("tabindex", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Router_NavigatesWithLinksAndNavigationManager()
    {
        #region ComponentTestHost_Routing
        await using var host = new ComponentTestHost();
        var app = await host.RenderAsync<App>();
        Assert.Equal("Home", app.Find("h1").TextContent);
        Assert.Equal("active", app.GetByText("Home link").GetAttribute("class"));

        await app.GetByRole("link", "About").ClickAsync();
        Assert.Equal("About", app.Find("h1").TextContent);
        Assert.Equal("https://localhost/about", host.NavigationManager.Uri);
        Assert.Equal("https://localhost/about", host.BrowsingContext.Window.Location.Href);

        await app.GetByRole("button", "Back").ClickAsync();
        Assert.Equal("Home", app.Find("h1").TextContent);

        await host.NavigateAsync("/missing");
        Assert.Equal("Not found", app.Find("p").TextContent);
        #endregion
    }

    [Fact]
    public async Task StyledCard_ComputedStyleAndScreenshot()
    {
        #region ComponentTestHost_Snapshots
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            Viewport = new ViewportOptions { Width = 400, Height = 300 },
            StyleSheets = { "body { margin: 0 } .card { width: 200px; padding: 10px; background: rgb(0, 128, 0); color: white }" },
        });
        var card = await host.RenderAsync<StyledCard>(parameters => parameters
            .Add(c => c.Title, "Title")
            .AddChildContent("Some <em>content</em>"));

        var element = card.Find(".card");
        Assert.Equal("rgb(0, 128, 0)", host.BrowsingContext.Window.GetComputedStyle(element).BackgroundColor);
        Assert.Equal(220, element.GetBoundingClientRect().Width);

        var png = card.TakeScreenshotAsPng();
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], png.Take(4));

        Assert.Equal("""
            - heading "Title" [level=2]
            - paragraph:
              - text: Some
              - emphasis: content
            """, card.GetAccessibilitySnapshot());
        #endregion
    }

    [Fact]
    public async Task StyledCard_ScreenshotMatchesTheSnapshot()
    {
        #region ComponentTestHost_ScreenshotSnapshot
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            Viewport = new ViewportOptions { Width = 400, Height = 300 },
            StyleSheets = { "body { margin: 0 } .card { width: 200px; padding: 10px; background: rgb(0, 128, 0); color: white; font-family: sans-serif }" },
        });
        var card = await host.RenderAsync<StyledCard>(parameters => parameters
            .Add(c => c.Title, "Title")
            .AddChildContent("Some <em>content</em>"));

        // The first run writes __snapshots__/ComponentTestHostTests_StyledCard_ScreenshotMatchesTheSnapshot.actual.png: check it and
        // rename it to .verified.png (or run with SNAPSHOTTESTING_STRATEGY=Overwrite); the next runs compare the screenshot with it
        Snapshot.Validate(card.TakeScreenshotAsPng(), SnapshotType.Png);
        #endregion
    }

    [Fact]
    public async Task Markup_DiffsMarkupSvgAndChildComponents()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync<Markup>(parameters => parameters.Add(c => c.Children, [1, 2]));
        Assert.Equal("http://www.w3.org/2000/svg", component.Find("circle").NamespaceUri);
        Assert.Equal(2, component.FindComponents<Counter>().Count);

        await component.SetParametersAsync(parameters => parameters
            .Add(c => c.Html, "<i>italic</i>")
            .Add(c => c.Radius, 3)
            .Add(c => c.Children, [3]));
        Assert.Equal("""
            <div id="container">
              <i>italic</i>
              <svg width="10" height="10">
                <circle cx="5" cy="5" r="3"></circle>
              </svg>
              <p role="status">Current count: 0</p>
              <button class="btn">Click me</button>
            </div>
            """, component.Markup);

        await component.SetParametersAsync(parameters => parameters.Add(c => c.ShowMarkup, false));
        Assert.Equal("<svg", component.Find("#container").InnerHtml.Trim()[..4]);
        Assert.Equal(3, component.FindComponent<Counter>().Instance.IncrementAmount);
    }

    [Fact]
    public async Task EventModifiers_PreventDefaultAndStopPropagation()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync<EventModifiers>();

        // @onclick:stopPropagation: the handler of the parent does not run
        await component.Find("#stopped").ClickAsync();
        Assert.Equal((1, 0), (component.Instance.InnerClicks, component.Instance.OuterClicks));
        await component.Find("#bubbling").ClickAsync();
        Assert.Equal((2, 1), (component.Instance.InnerClicks, component.Instance.OuterClicks));

        // @onclick:preventDefault: the check box is not checked, the link is not followed
        await component.Find("#prevented").ClickAsync();
        Assert.False(component.Find<HtmlInputElement>("#prevented").Checked);
        await component.Find("#link").ClickAsync();
        Assert.Equal(1, component.Instance.LinkClicks);
        Assert.Equal("https://localhost/", host.Url);
    }

    [Fact]
    public async Task EventCallbacks_AsyncCallbacksAreAwaited()
    {
        await using var host = new ComponentTestHost();
        var events = new List<string>();
        var button = await host.RenderAsync<SaveButton>(parameters => parameters
            .Add(c => c.OnSaving, async () =>
            {
                await Task.Delay(20);
                events.Add("saving");
            })
            .Add(c => c.OnSave, async (string value) =>
            {
                await Task.Delay(20);
                events.Add("save " + value);
            }));

        // The click waits for the event handler, which awaits the tasks of the callbacks
        await button.GetByRole("button", "Save").ClickAsync();

        Assert.Equal(["saving", "save data"], events);
        Assert.Equal("Saved", button.GetByRole("status").TextContent);
    }

    [Fact]
    public async Task Services_AreInjected()
    {
        await using var host = new ComponentTestHost();
        host.Services.AddSingleton(new Greeting("Hello"));
        var component = await host.RenderAsync(builder =>
        {
            builder.OpenComponent<GreetingComponent>(0);
            builder.CloseComponent();
        });

        Assert.Equal("<p>Hello</p>", component.Markup);
    }

    [Fact]
    public async Task Markup_RemovesTheElementReferenceAndScopedCssAttributes()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync(builder =>
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "b-abcdef1234", "");
            builder.AddAttribute(2, "class", "box");
            builder.AddAttribute(3, "b-0123456789", "");
            builder.AddElementReferenceCapture(4, _ => { });
            builder.OpenElement(5, "span");
            builder.AddAttribute(6, "b-short", "");
            builder.AddAttribute(7, "b-abc_ef1234", "");
            builder.AddContent(8, "Text");
            builder.CloseElement();
            builder.CloseElement();
        });

        var defaultMarkup = component.GetMarkup(new MarkupOptions { Indent = false });
        Assert.DoesNotContain("_bl_", defaultMarkup, StringComparison.Ordinal);
        Assert.Contains("b-abcdef1234", defaultMarkup, StringComparison.Ordinal);

        var withoutScopedCss = component.GetMarkup(new MarkupOptions { Indent = false, RemoveScopedCssAttributes = true });
        Assert.Equal("<div class=\"box\"><span b-short=\"\" b-abc_ef1234=\"\">Text</span></div>", withoutScopedCss);

        var withReferences = component.GetMarkup(new MarkupOptions { Indent = false, RemoveElementReferenceAttributes = false, RemoveScopedCssAttributes = true });
        Assert.StartsWith("<div class=\"box\" _bl_", withReferences, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispose_RunsTheJavaScriptCallsOfTheDisposedServices()
    {
        // A service that releases a JavaScript object when it is disposed calls the page: the event loop of the page
        // must run while the host waits for the disposal
        var results = new List<string>();
        var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            EnableJavaScript = true,
            HostPage = "<!DOCTYPE html><html><head><script>window.release = () => 'released';</script></head><body></body></html>",
        });
        host.Services.AddSingleton(provider => new JavaScriptDisposable(provider.GetRequiredService<Microsoft.JSInterop.IJSRuntime>(), results));
        _ = host.ServiceProvider.GetRequiredService<JavaScriptDisposable>();

        await host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(["released"], results);
    }

    [Fact]
    public async Task Select_KeepsTheSelectionOfTheUserWhenItsOptionsAreRendered()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync<BoundSelect>();
        foreach (var label in new[] { "Native", "Component" })
        {
            Assert.Equal("a", component.GetByLabel(label).InputValue);
        }

        foreach (var (label, value) in new[] { ("Native", "b"), ("Component", "c") })
        {
            // The text of the options depends on the value: they are rendered again after the selection
            await component.GetByLabel(label).SelectOptionAsync(value);
            Assert.Equal(value, component.Instance.Value);
            Assert.Equal(value, component.GetByLabel("Native").InputValue);
            Assert.Equal(value, component.GetByLabel("Component").InputValue);

            await component.GetByRole("button", "Add an option").ClickAsync();
            Assert.Equal(value, component.Instance.Value);
            Assert.Equal(value, component.GetByLabel("Native").InputValue);
            Assert.Equal(value, component.GetByLabel("Component").InputValue);
        }

        // The value and its option are set by the same render
        await component.GetByRole("button", "Add and select").ClickAsync();
        Assert.Equal("e", component.GetByLabel("Native").InputValue);
        Assert.Equal("e", component.GetByLabel("Component").InputValue);
    }

    [Fact]
    public async Task Select_MultipleKeepsTheSelectionOfTheUserWhenAnOptionIsAdded()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync<BoundSelect>();
        Assert.Equal(["a", "c"], GetSelectedValues());

        await component.GetByLabel("Multiple").SelectOptionAsync("b", "c");
        Assert.Equal(["b", "c"], component.Instance.Values);
        await component.GetByRole("button", "Add an option").ClickAsync();
        Assert.Equal(["b", "c"], GetSelectedValues());

        string[] GetSelectedValues() => [.. component.Find("[aria-label=Multiple]").QuerySelectorAll<HtmlOptionElement>("option").Where(option => option.Selected).Select(option => option.Value)];
    }

    [Fact]
    public async Task TimeInputs_BindTheValuesOfTheBrowser()
    {
        await using var host = new ComponentTestHost();
        var form = await host.RenderAsync<TimeForm>();
        Assert.Equal("10:20", form.Locator("#time").InputValue);
        Assert.Equal("10:20:30", form.Locator("#precise-time").InputValue);
        Assert.Equal("2026-01-02T03:04", form.Locator("#date-time").InputValue);

        await form.Locator("#time").FillAsync("07:30");
        Assert.Equal(new TimeOnly(7, 30), form.Instance.Time);
        Assert.Equal("07:30", form.Locator("#time").InputValue);

        await form.Locator("#precise-time").FillAsync("07:30:15");
        Assert.Equal(new TimeOnly(7, 30, 15), form.Instance.PreciseTime);
        Assert.Equal("07:30:15", form.Locator("#precise-time").InputValue);

        await form.Locator("#date-time").FillAsync("2026-05-06T07:08");
        Assert.Equal(new DateTime(2026, 5, 6, 7, 8, 0), form.Instance.DateTime);
        await form.Locator("#date-time").FillAsync("2026-06-07T08:09:00");
        Assert.Equal(new DateTime(2026, 6, 7, 8, 9, 0), form.Instance.DateTime);
        Assert.Equal("2026-06-07T08:09", form.Locator("#date-time").InputValue);

        await form.Locator("#component").FillAsync("2026-07-08T09:10");
        Assert.Equal(new DateTime(2026, 7, 8, 9, 10, 0), form.Instance.DateTime);
    }

    [Fact]
    public async Task Value_IsAppliedAfterTheOtherAttributesOfTheInput()
    {
        // The value attribute comes before max: the default maximum of a range (100) must not clamp the value
        await using var host = new ComponentTestHost();
        var form = await host.RenderAsync<TimeForm>();
        Assert.Equal("300", form.Locator("#range").InputValue);
    }

    [Fact]
    public async Task Events_BubbleWhenAHandlerRemovesTheElement()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync<RemovedButton>();

        await component.GetByRole("button", "Remove without bubbling").ClickAsync();
        Assert.False(component.Instance.ShowStoppedButton);
        Assert.Equal(0, component.Instance.OuterClicks);

        await component.GetByRole("button", "Remove").ClickAsync();
        Assert.False(component.Instance.ShowButton);
        Assert.Equal(1, component.Instance.OuterClicks);
    }

    [Fact]
    public async Task Focus_IsKeptWhenAKeyedElementMoves()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync<KeyedInputs>();
        foreach (var id in new[] { "one", "three" })
        {
            var input = component.Find("#" + id);
            await input.ClickAsync();
            await host.Input.PressAsync("a");
            Assert.Same(input, host.Document.ActiveElement);
        }

        Assert.Equal(["one", "two", "three"], component.FindAll("input").Select(input => input.Id));
        Assert.Equal("three", component.Instance.Focused[^1]);
    }

    [Fact]
    public async Task Focus_IsNotMovedByACancelledCall()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync<KeyedInputs>();
        var runtime = host.ServiceProvider.GetRequiredService<IJSRuntime>();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await host.InvokeAsync(async () =>
        {
            await Assert.ThrowsAsync<TaskCanceledException>(() => runtime.InvokeVoidAsync("Blazor._internal.domWrapper.focusBySelector", cancellation.Token, "#two").AsTask());
            Assert.NotSame(component.Find("#two"), host.Document.ActiveElement);

            await runtime.InvokeVoidAsync("Blazor._internal.domWrapper.focusBySelector", CancellationToken.None, "#two");
            Assert.Same(component.Find("#two"), host.Document.ActiveElement);
        });
    }

    [Fact]
    public async Task FocusOnNavigate_FocusesTheHeading()
    {
        await using var host = new ComponentTestHost();
        var app = await host.RenderAsync<FocusApp>();
        await app.GetByRole("link", "About").ClickAsync();

        Assert.Equal("About", host.Document.ActiveElement?.TextContent);
        Assert.Equal("-1", app.Find("h1").GetAttribute("tabindex"));
    }

    [Fact]
    public async Task NavigationLock_AllowsOrPreventsTheInternalNavigations()
    {
        await using var host = new ComponentTestHost();
        var allow = false;
        var handled = 0;
        _ = await host.RenderAsync<App>();
        var guard = await host.RenderAsync<NavigationGuard>(parameters => parameters.Add(c => c.Handler, async context =>
        {
            // The action waits for the handler
            await Task.Delay(20);
            handled++;
            if (!allow)
            {
                context.PreventNavigation();
            }
        }));

        await host.NavigateAsync("/about");
        await guard.GetByRole("link").ClickAsync();
        Assert.Equal(2, handled);
        Assert.Equal(["https://localhost/about", "https://localhost/guarded"], guard.Instance.Targets);
        Assert.Equal("https://localhost/", host.NavigationManager.Uri);
        Assert.Equal("https://localhost/", host.Url);
        Assert.Empty(host.NavigationManager.History);

        allow = true;
        await host.NavigateAsync("/about");
        Assert.Equal("https://localhost/about", host.NavigationManager.Uri);
        await guard.GetByRole("link").ClickAsync();
        Assert.Equal("https://localhost/guarded", host.NavigationManager.Uri);
        Assert.Equal("https://localhost/guarded", host.Url);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NavigationLock_ConfirmsTheExternalNavigations(bool enableJavaScript)
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions { EnableJavaScript = enableJavaScript });
        var guard = await host.RenderAsync<NavigationGuard>(parameters => parameters.Add(c => c.ConfirmExternalNavigation, true));
        Assert.True(IsUnloadPrevented());

        await guard.SetParametersAsync(parameters => parameters.Add(c => c.ConfirmExternalNavigation, false));
        Assert.False(IsUnloadPrevented());

        bool IsUnloadPrevented()
        {
            var unload = new Event("beforeunload", new EventInit { Cancelable = true });
            host.BrowsingContext.Window.DispatchEvent(unload);
            return unload.DefaultPrevented;
        }
    }

    [Fact]
    public async Task History_BackAndForwardRenderThePages()
    {
        await using var host = new ComponentTestHost();
        var app = await host.RenderAsync<App>();
        await host.InvokeAsync(() => host.NavigationManager.NavigateTo("/about", new Microsoft.AspNetCore.Components.NavigationOptions { HistoryEntryState = "about state" }));
        await host.NavigateAsync("/query?Name=Ada");

        await GoAsync(-1);
        Assert.Equal("About", app.Find("h1").TextContent);
        Assert.Equal("https://localhost/about", host.NavigationManager.Uri);
        Assert.Equal("about state", host.NavigationManager.HistoryEntryState);

        await GoAsync(-1);
        Assert.Equal("Home", app.Find("h1").TextContent);
        Assert.Null(host.NavigationManager.HistoryEntryState);

        await GoAsync(2);
        Assert.Equal("Query", app.Find("h1").TextContent);
        Assert.Equal("https://localhost/query?Name=Ada", host.NavigationManager.Uri);
        Assert.Equal("https://localhost/query?Name=Ada", host.Url);

        Task GoAsync(int delta) => host.InvokeAsync(() => host.BrowsingContext.Window.History.Go(delta));
    }

    [Fact]
    public async Task History_TheLocationChangingHandlersPreventATraversal()
    {
        await using var host = new ComponentTestHost();
        var app = await host.RenderAsync<App>();
        await host.NavigateAsync("/about");
        var allow = false;
        var guard = await host.RenderAsync<NavigationGuard>(parameters => parameters.Add(c => c.Handler, async context =>
        {
            await Task.Yield();
            if (!allow)
            {
                context.PreventNavigation();
            }
        }));

        await host.InvokeAsync(() => host.BrowsingContext.Window.History.Back());
        Assert.Equal(["https://localhost/"], guard.Instance.Targets);
        Assert.Equal("About", app.Find("h1").TextContent);
        Assert.Equal("https://localhost/about", host.Url);
        Assert.Equal("https://localhost/about", host.NavigationManager.Uri);

        allow = true;
        await host.InvokeAsync(() => host.BrowsingContext.Window.History.Back());
        Assert.Equal("Home", app.Find("h1").TextContent);
        Assert.Equal("https://localhost/", host.Url);
        Assert.Equal("https://localhost/", host.NavigationManager.Uri);
    }

    [Fact]
    public async Task Navigation_TheExceptionsOfTheHandlersFailTheAction()
    {
        await using var host = new ComponentTestHost();
        _ = await host.RenderAsync<App>();
        EventHandler<Microsoft.AspNetCore.Components.Routing.LocationChangedEventArgs> handler = (_, _) => throw new InvalidOperationException("handler failed");
        host.NavigationManager.LocationChanged += handler;
        var exception = await Assert.ThrowsAsync<ComponentException>(() => host.NavigateAsync("/about"));
        Assert.Equal("handler failed", exception.Message);
        host.NavigationManager.LocationChanged -= handler;

        using var registration = host.NavigationManager.RegisterLocationChangingHandler(async _ =>
        {
            await Task.Yield();
            throw new InvalidOperationException("changing handler failed");
        });
        exception = await Assert.ThrowsAsync<ComponentException>(() => host.NavigateAsync("/"));
        Assert.Equal("changing handler failed", exception.Message);
        Assert.Equal("https://localhost/about", host.NavigationManager.Uri);
    }

    [Fact]
    public async Task Navigation_TheExternalNavigationsAreRecorded()
    {
        await using var host = new ComponentTestHost();
        _ = await host.RenderAsync<App>();
        await host.NavigateAsync("https://example.com/page");

        Assert.Equal("https://example.com/page", Assert.Single(host.NavigationManager.History).Uri);
        Assert.Equal("https://localhost/", host.NavigationManager.Uri);
        Assert.Equal("https://localhost/", host.Url);
    }

    [Fact]
    public async Task CustomEventArgs_TheExceptionOfTheFactoryFailsTheAction()
    {
        await using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            CustomEventArgs = { ["customevent"] = _ => throw new InvalidOperationException("bad factory") },
        });
        var component = await host.RenderAsync(builder =>
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "oncustomevent", EventCallback.Factory.Create<EventArgs>(this, () => { }));
            builder.CloseElement();
        });

        var exception = await Assert.ThrowsAsync<ComponentException>(() => host.InvokeAsync(() => component.Find("div").DispatchEvent(new Event("customevent", new EventInit { Bubbles = true }))));
        Assert.Equal("bad factory", exception.Message);
    }

    [Fact]
    public async Task Services_OfABlazorApplicationAreRegistered()
    {
        await using var host = new ComponentTestHost();
        var app = await host.RenderAsync<App>();
        await host.NavigateAsync("/query?Name=bob");
        Assert.Equal("bob", app.Find("#name").TextContent);
        await host.NavigateAsync("/query");
        Assert.Equal("(none)", app.Find("#name").TextContent);

        var counter = await host.RenderAsync<PersistentCounter>();
        Assert.Equal("<p>42</p>", counter.Markup);

        var boundary = await host.RenderAsync<Microsoft.AspNetCore.Components.Web.ErrorBoundary>(parameters => parameters
            .Add(c => c.ChildContent, (RenderFragment)(_ => throw new InvalidOperationException("render failed")))
            .Add(c => c.ErrorContent, exception => builder => builder.AddContent(0, "Error: " + exception.Message)));
        Assert.Equal("Error: render failed", boundary.Markup);
    }

    [Fact]
    public async Task WaitForAsync_ReportsAnExceptionThrownDuringTheEvaluationOfTheCondition()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync(builder =>
        {
            builder.OpenElement(0, "button");
            builder.AddAttribute(1, "onclick", EventCallback.Factory.Create(this, () => throw new InvalidOperationException("handler failed")));
            builder.CloseElement();
        });

        // The exception is reported after the wait looked for exceptions, as when a handler fails on another thread
        var exception = await Assert.ThrowsAsync<ComponentException>(() => host.WaitForAsync(() =>
        {
            component.Find("button").DispatchEvent(new Event("click", new EventInit { Bubbles = true }));
            return true;
        }));
        Assert.Equal("handler failed", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dispose_ReportsTheExceptionsAndDisposesTheServices(bool async)
    {
        var host = new ComponentTestHost();
        host.Services.AddSingleton<DisposableService>();
        var service = host.ServiceProvider.GetRequiredService<DisposableService>();
        _ = await host.RenderAsync<ThrowOnDispose>();

        var exception = async
            ? await Assert.ThrowsAsync<ComponentException>(async () => await host.DisposeAsync())
            : Assert.Throws<ComponentException>(host.Dispose);

        Assert.Equal("dispose failed", exception.Message);
        Assert.Equal(1, service.DisposeCount);
        Assert.True(host.BrowsingContext.EventLoop.IsDisposed);

        // The exceptions are reported once
        await host.DisposeAsync();
        host.Dispose();
        Assert.Equal(1, service.DisposeCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dispose_KeepsTheComponentsAndTheServices(bool async)
    {
        var host = new ComponentTestHost();
        host.Services.AddSingleton<DisposableService>();
        var service = host.ServiceProvider.GetRequiredService<DisposableService>();
        var component = await host.RenderAsync<Counter>();
        var markup = component.Markup;
        await DisposeAsync(host);

        Assert.NotEmpty(markup);
        Assert.Equal(markup, component.Markup);
        Assert.Throws<ObjectDisposedException>(host.ServiceProvider.GetRequiredService<DisposableService>);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => host.RenderAsync<Counter>());

        await host.DisposeAsync();
        host.Dispose();
        Assert.Equal(1, service.DisposeCount);

        // The services are not built after the disposal
        host = new ComponentTestHost();
        await DisposeAsync(host);
        Assert.Throws<ObjectDisposedException>(() => host.ServiceProvider);

        async Task DisposeAsync(ComponentTestHost host)
        {
            if (async)
            {
                await host.DisposeAsync();
            }
            else
            {
                host.Dispose();
            }
        }
    }

    [Fact]
    public async Task Dispose_ReportsAllTheExceptions()
    {
        var host = new ComponentTestHost();
        host.Services.AddSingleton<ThrowingAsyncService>();
        _ = host.ServiceProvider.GetRequiredService<ThrowingAsyncService>();
        var component = await host.RenderAsync(builder =>
        {
            builder.OpenComponent<ThrowingAsyncComponent>(0);
            builder.CloseComponent();
        });

        var exception = await Assert.ThrowsAsync<AggregateException>(() => host.DisposeAsync().AsTask());
        Assert.Equal(["component", "service"], exception.InnerExceptions.Select(ex => ex.Message));
        Assert.True(host.BrowsingContext.IsDestroyed);

        // The second call does nothing
        await host.DisposeAsync();
    }

    [Fact]
    public async Task Markup_OfAForeignObjectIsHtml()
    {
        await using var host = new ComponentTestHost();
        var component = await host.RenderAsync(builder =>
        {
            builder.OpenElement(0, "svg");
            builder.AddMarkupContent(1, "<circle r=\"1\"></circle>");
            builder.OpenElement(2, "foreignObject");
            builder.AddMarkupContent(3, "<button>go</button><input>");
            builder.CloseElement();
            builder.CloseElement();
        });

        Assert.IsAssignableTo<SvgElement>(component.Find("circle"));
        Assert.IsType<HtmlButtonElement>(component.Find("button"));
        Assert.IsType<HtmlInputElement>(component.Find("input"));
    }

    private sealed class DisposableService : IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose() => DisposeCount++;
    }

    private sealed class ThrowOnDispose : ComponentBase, IDisposable
    {
        public void Dispose() => throw new InvalidOperationException("dispose failed");
    }

    private sealed class JavaScriptDisposable(Microsoft.JSInterop.IJSRuntime jsRuntime, List<string> results) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => results.Add(await jsRuntime.InvokeAsync<string>("release", []));
    }

    private sealed record Greeting(string Text);

    private sealed class GreetingComponent : ComponentBase
    {
        [Inject]
        public Greeting Greeting { get; set; } = default!;

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "p");
            builder.AddContent(1, Greeting.Text);
            builder.CloseElement();
        }
    }

    private sealed class ThrowingAsyncService : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            throw new InvalidOperationException("service");
        }
    }

    private sealed class ThrowingAsyncComponent : ComponentBase, IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            throw new InvalidOperationException("component");
        }
    }
}
