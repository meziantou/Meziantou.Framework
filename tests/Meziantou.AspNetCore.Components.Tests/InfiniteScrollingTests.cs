using Meziantou.AspNetCore.Components.Tests.TestComponents;
using Meziantou.AspNetCore.Testing.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Meziantou.AspNetCore.Components.Tests;

public sealed class InfiniteScrollingTests
{
    [Fact]
    public async Task LoadsTheNextPagesWhenTheUserScrolls()
    {
        // The component imports its module, observes its last element with an IntersectionObserver, and the observer
        // calls LoadMoreItems on a DotNetObjectReference: everything runs in the page
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        var requests = new List<int>();
        var page = await host.RenderAsync<InfiniteScrollingPage>(parameters => parameters.Add(c => c.ItemsProvider, request =>
        {
            requests.Add(request.StartIndex);
            var count = request.StartIndex < 15 ? 5 : 0;
            return Task.FromResult(Enumerable.Range(request.StartIndex, count));
        }));

        // The first page fills the scroll container (5 items of 40px in 100px): the last element is not visible anymore
        await host.WaitForAssertionAsync(() => Assert.HasCount(5, page.FindAll(".item")));
        Assert.Equal([0], requests);

        var scroller = page.Find("#scroller");
        for (var expected = 10; expected <= 15; expected += 5)
        {
            await host.Input.WheelAsync(scroller, 0, 1000);
            await host.WaitForAssertionAsync(() => Assert.HasCount(expected, page.FindAll(".item")));
        }

        // The provider returns no item: the enumeration is completed
        await host.Input.WheelAsync(scroller, 0, 1000);
        await host.WaitForAssertionAsync(() => Assert.Equal([0, 5, 10, 15], requests));
        Assert.Equal("Item 14", page.FindAll(".item")[^1].TextContent);
        Assert.Empty(host.ScriptErrors);
    }

    private static Task<IEnumerable<int>> GetPage(List<int> requests, InfiniteScrollingItemsProviderRequest request, int pageSize = 5, int maxItems = 1000)
    {
        lock (requests)
        {
            requests.Add(request.StartIndex);
        }

        return Task.FromResult(Enumerable.Range(request.StartIndex, Math.Clamp(maxItems - request.StartIndex, 0, pageSize)));
    }

    // Lets the script load items it must not load: the observer has reported the state of the end of the list after two frames
    private static async Task WaitForPendingLoadsAsync(ComponentTestHost host)
    {
        await host.WaitForIdleAsync();
        await Task.Delay(200, TestContext.Current.CancellationToken);
        await host.WaitForIdleAsync();
    }

    [Theory]
    [InlineData("body { overflow-x: hidden; }", null)]
    [InlineData("html, body { overflow-x: hidden; }", null)]
    [InlineData(null, "overflow: hidden")]
    [InlineData(null, "overflow: clip")]
    [InlineData(null, "overflow-x: hidden")]
    [InlineData(null, "overflow: auto")]
    public async Task LoadsOnePageWhenAnAncestorGrowsWithItsContent(string? styleSheet, string? ancestorStyle)
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript(styleSheet);
        var requests = new List<int>();
        var page = await host.RenderAsync<InfiniteScrollingPage>(parameters => parameters
            .Add(c => c.AncestorStyle, ancestorStyle)
            .Add(c => c.ItemsProvider, request => GetPage(requests, request, pageSize: 40)));

        // 40 items of 40px do not fit in the viewport
        await host.WaitForAssertionAsync(() => Assert.HasCount(40, page.FindAll(".item")));
        await WaitForPendingLoadsAsync(host);
        Assert.Equal([0], requests);

        await host.Input.WheelAsync(page.FindAll(".item")[0], 0, 10_000);
        await host.WaitForAssertionAsync(() => Assert.HasCount(80, page.FindAll(".item")));
        await WaitForPendingLoadsAsync(host);
        Assert.Equal([0, 40], requests);
        Assert.Empty(host.ScriptErrors);
    }

    [Fact]
    public async Task LoadsTheNextPagesInAHorizontalContainer()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript(".item { width: 100px; flex-shrink: 0; }");
        var requests = new List<int>();
        var page = await host.RenderAsync<InfiniteScrollingPage>(parameters => parameters
            .Add(c => c.AncestorStyle, "overflow-x: scroll; display: flex; flex-direction: row; max-width: 200px")
            .Add(c => c.ItemsProvider, request => GetPage(requests, request)));

        await host.WaitForAssertionAsync(() => Assert.HasCount(5, page.FindAll(".item")));
        await WaitForPendingLoadsAsync(host);
        Assert.Equal([0], requests);

        await host.Input.WheelAsync(page.Find("#scroller"), 1000, 0);
        await host.WaitForAssertionAsync(() => Assert.HasCount(10, page.FindAll(".item")));
    }

    [Fact]
    public async Task LoadsPagesUntilTheViewIsFull()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        var requests = new List<int>();
        var page = await host.RenderAsync<InfiniteScrollingPage>(parameters => parameters.Add(c => c.ItemsProvider, request => GetPage(requests, request, pageSize: 1)));

        // The container has a height of 100px, and an item of 40px
        await host.WaitForAssertionAsync(() => Assert.HasCount(3, page.FindAll(".item")));
        await WaitForPendingLoadsAsync(host);
        Assert.Equal([0, 1, 2], requests);
    }

    [Fact]
    public async Task ANewProviderReplacesTheItemsAfterTheEndOfTheList()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        var requests = new List<int>();
        var page = await host.RenderAsync<InfiniteScrollingPage>(parameters => parameters.Add(c => c.ItemsProvider, request => GetPage(requests, request, pageSize: 2, maxItems: 2)));
        await host.WaitForAssertionAsync(() => Assert.Equal([0, 2], requests));
        Assert.Equal(["Item 0", "Item 1"], page.FindAll(".item").Select(item => item.TextContent));

        var newRequests = new List<int>();
        await page.SetParametersAsync(parameters => parameters.Add(c => c.ItemsProvider, async request =>
        {
            var items = await GetPage(newRequests, request, pageSize: 2, maxItems: 2);
            return items.Select(item => item + 100);
        }));

        await host.WaitForAssertionAsync(() => Assert.Equal(["Item 100", "Item 101"], page.FindAll(".item").Select(item => item.TextContent)));
        await host.WaitForAssertionAsync(() => Assert.Equal([0, 2], newRequests));
    }

    [Fact]
    public async Task ANewProviderCancelsTheRunningLoad()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<IEnumerable<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = await host.RenderAsync<InfiniteScrollingPage>(parameters => parameters.Add(c => c.ItemsProvider, request =>
        {
            started.TrySetResult(request.CancellationToken);
            return result.Task;
        }));
        await host.WaitForAsync(() => started.Task.IsCompleted);
        var cancellationToken = await started.Task;
        await host.WaitForAssertionAsync(() => Assert.HasCount(1, page.FindAll(".loading")));

        var requests = new List<int>();
        await page.SetParametersAsync(parameters => parameters.Add(c => c.ItemsProvider, request => GetPage(requests, request)));
        Assert.True(cancellationToken.IsCancellationRequested);
        await host.WaitForAssertionAsync(() => Assert.HasCount(5, page.FindAll(".item")));

        // The provider that ignores the cancellation token does not change the list, even if it fails
        result.SetException(new InvalidOperationException("Too late"));
        await WaitForPendingLoadsAsync(host);
        Assert.HasCount(5, page.FindAll(".item"));
        Assert.Empty(page.FindAll(".loading"));
        Assert.Equal([0], requests);
    }

    [Fact]
    public async Task TheSequenceOfACanceledLoadIsNotEnumerated()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<IEnumerable<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = await host.RenderAsync<InfiniteScrollingPage>(parameters => parameters.Add(c => c.ItemsProvider, request =>
        {
            started.TrySetResult();
            return result.Task;
        }));
        await host.WaitForAsync(() => started.Task.IsCompleted);

        await page.SetParametersAsync(parameters => parameters.Add(c => c.ItemsProvider, request => GetPage([], request)));
        await host.WaitForAssertionAsync(() => Assert.HasCount(5, page.FindAll(".item")));

        var enumerated = false;
        result.SetResult(GetItems());
        await WaitForPendingLoadsAsync(host);
        Assert.False(enumerated);
        Assert.HasCount(5, page.FindAll(".item"));

        IEnumerable<int> GetItems()
        {
            enumerated = true;
            yield return 1;
        }
    }

    [Fact]
    public async Task AFailedLoadIsRetriedWhenTheUserScrollsBackToTheEnd()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        var requests = new List<int>();
        var fail = false;
        var page = await host.RenderAsync<InfiniteScrollingPage>(parameters => parameters
            .Add(c => c.HandleErrors, true)
            .Add(c => c.ItemsProvider, request =>
            {
                var items = GetPage(requests, request);
                return fail ? throw new InvalidOperationException("Network error") : items;
            }));
        await host.WaitForAssertionAsync(() => Assert.HasCount(5, page.FindAll(".item")));

        fail = true;
        var scroller = page.Find("#scroller");
        await host.Input.WheelAsync(scroller, 0, 1000);
        await host.WaitForAssertionAsync(() => Assert.Equal("Network error", page.Find("#error").TextContent));

        // The items stay, the loading indicator does not, and the load is not retried in a loop while the end is visible
        await WaitForPendingLoadsAsync(host);
        Assert.Equal([0, 5], requests);
        Assert.HasCount(5, page.FindAll(".item"));
        Assert.Empty(page.FindAll(".loading"));

        fail = false;
        await host.Input.WheelAsync(scroller, 0, -1000);
        await WaitForPendingLoadsAsync(host);
        Assert.Equal([0, 5], requests);

        await host.Input.WheelAsync(scroller, 0, 1000);
        await host.WaitForAssertionAsync(() => Assert.HasCount(10, page.FindAll(".item")));
        Assert.Equal([0, 5, 5], requests);
        Assert.Empty(host.ScriptErrors);
    }

    [Fact]
    public async Task AFailedLoadIsReportedToTheErrorBoundary()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        host.Services.AddSingleton<IErrorBoundaryLogger, NullErrorBoundaryLogger>();
        var page = await host.RenderAsync<InfiniteScrollingErrorBoundaryPage>(parameters => parameters.Add(c => c.ItemsProvider, _ => throw new InvalidOperationException("Network error")));

        await host.WaitForAssertionAsync(() => Assert.Equal("Network error", page.Find("#boundary").TextContent));
    }

    [Fact]
    public async Task ASequenceThatThrowsDoesNotAddItsFirstItems()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        var page = await host.RenderAsync<InfiniteScrollingPage>(parameters => parameters
            .Add(c => c.HandleErrors, true)
            .Add(c => c.ItemsProvider, _ => Task.FromResult(GetItems())));

        await host.WaitForAssertionAsync(() => Assert.Equal("Sequence error", page.Find("#error").TextContent));
        Assert.Empty(page.FindAll(".item"));

        static IEnumerable<int> GetItems()
        {
            yield return 1;
            throw new InvalidOperationException("Sequence error");
        }
    }

    [Fact]
    public async Task RefreshDataAsyncWorksBeforeTheScriptIsLoaded()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        var requests = new List<int>();
        var page = await host.RenderAsync<InfiniteScrollingPage>(parameters => parameters
            .Add(c => c.RefreshAfterFirstRender, true)
            .Add(c => c.ItemsProvider, request => GetPage(requests, request)));

        await host.WaitForAssertionAsync(() => Assert.HasCount(5, page.FindAll(".item")));
        await WaitForPendingLoadsAsync(host);
        Assert.Equal([0], requests);

        await host.Input.WheelAsync(page.Find("#scroller"), 0, 1000);
        await host.WaitForAssertionAsync(() => Assert.HasCount(10, page.FindAll(".item")));
        Assert.Empty(host.ScriptErrors);
    }
}
