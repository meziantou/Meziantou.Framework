---
title: Infinite scrolling
description: Load more items when the user reaches the end of a list, page through an API, reset the list, and use it in tables and scrollable containers.
---

[InfiniteScrolling\<T\>](cref:Meziantou.AspNetCore.Components.InfiniteScrolling{T}) asks for more items when the end of the list becomes visible:

<!-- ref:../../../samples/BlazorAppSample/Pages/InfiniteScrollingDemo.razor;format=md-fenced-code-block -->
```razor
@page "/infinite-scrolling"

<h1>Infinite scrolling!</h1>

<InfiniteScrolling ItemsProvider="GetItems">
    <ItemTemplate Context="item">
        <div>Item @item</div>
    </ItemTemplate>
    <LoadingTemplate>
        <div><span class="oi oi-reload spin"></span> Loading more items...</div>
    </LoadingTemplate>
</InfiniteScrolling>

@code {
    async Task<IEnumerable<int>> GetItems(InfiniteScrollingItemsProviderRequest request)
    {
        await Task.Delay(500);
        return Enumerable.Range(request.StartIndex, 10);
    }
}
```
<!-- endref -->

[ItemsProvider](cref:Meziantou.AspNetCore.Components.InfiniteScrolling{T}.ItemsProvider) receives an [InfiniteScrollingItemsProviderRequest](cref:Meziantou.AspNetCore.Components.InfiniteScrollingItemsProviderRequest) and returns the next items:

- [StartIndex](cref:Meziantou.AspNetCore.Components.InfiniteScrollingItemsProviderRequest.StartIndex) is the number of items already loaded, which is the index of the first item to return.
- [CancellationToken](cref:Meziantou.AspNetCore.Components.InfiniteScrollingItemsProviderRequest.CancellationToken) is canceled when the list is reset or the component is disposed. Pass it to your API calls.
- Return an empty sequence when there is nothing left: the component stops asking.

[LoadingTemplate](cref:Meziantou.AspNetCore.Components.InfiniteScrolling{T}.LoadingTemplate) is displayed while a request is running. Only one request runs at a time.

The component watches the end of the list with an `IntersectionObserver` in the browser, so it only works once the component is interactive.

## Load pages from an API

Compute the page from [StartIndex](cref:Meziantou.AspNetCore.Components.InfiniteScrollingItemsProviderRequest.StartIndex):

<!-- ref:../../../samples/BlazorAppSample/Pages/InfiniteScrollingPaginationDemo.razor;format=md-fenced-code-block -->
```razor
@page "/infinite-scrolling-pagination"

<h1>Infinite scrolling!</h1>

<InfiniteScrolling ItemsProvider="GetItems">
    <ItemTemplate Context="item">
        <div>@item</div>
    </ItemTemplate>
    <LoadingTemplate>
        <div><span class="oi oi-reload spin"></span> Loading more items...</div>
    </LoadingTemplate>
</InfiniteScrolling>

@code {
    string[] AllItems = Enumerable.Range(0, 100).Select(i=> $"Item {i}").ToArray();

    async Task<IEnumerable<string>> GetItems(InfiniteScrollingItemsProviderRequest request)
    {
        const int PageSize = 20;
        var pageIndex = request.StartIndex / PageSize;

        // Simulate a call to an API or a DB to load a page
        await Task.Delay(500);
        return AllItems.Skip(pageIndex * PageSize).Take(PageSize).ToArray();
    }
}
```
<!-- endref -->

## Reset the list

Call [RefreshDataAsync](cref:Meziantou.AspNetCore.Components.InfiniteScrolling{T}.RefreshDataAsync) to discard the loaded items and start again from index 0, for instance when a search filter changes. The running request is canceled:

<!-- ref:../../../samples/BlazorAppSample/Pages/InfiniteScrollingSearchDemo.razor;format=md-fenced-code-block -->
```razor
@page "/infinite-scrolling-search"
@using System.Globalization

<h1>Infinite scrolling!</h1>

<input type="number" value="@query" @oninput="QueryChanged" />

<InfiniteScrolling @ref="InfiniteScrollingInstance" ItemsProvider="request => GetItems(request)">
    <ItemTemplate Context="item">
        <div>Item @item</div>
    </ItemTemplate>
    <LoadingTemplate>
        <div><span class="oi oi-reload spin"></span> Loading more items...</div>
    </LoadingTemplate>
</InfiniteScrolling>

@code {
    InfiniteScrolling<int>? InfiniteScrollingInstance;
    string? query = "0";

    async Task<IEnumerable<int>> GetItems(InfiniteScrollingItemsProviderRequest request)
    {
        if (!int.TryParse(query, System.Globalization.NumberStyles.None, CultureInfo.InvariantCulture, out var minValue))
        {
            minValue = 0;
        }

        await Task.Delay(500);
        return Enumerable.Range(request.StartIndex + minValue, 10);
    }

    private async Task QueryChanged(ChangeEventArgs e)
    {
		query = (string?)e.Value;
        await InfiniteScrollingInstance!.RefreshDataAsync();
    }
}
```
<!-- endref -->

Assigning another delegate to [ItemsProvider](cref:Meziantou.AspNetCore.Components.InfiniteScrolling{T}.ItemsProvider) also discards the items and starts again with the new provider. Two delegates are the same when they call the same method on the same object: a method (`ItemsProvider="GetItems"`), or a lambda that only uses the members of the component, is the same at each render. A lambda that captures a local variable, such as the variable of a `@foreach`, is another delegate each time, which resets the list whenever the parent renders: store it in a field instead.

## Handle errors

Set [OnError](cref:Meziantou.AspNetCore.Components.InfiniteScrolling{T}.OnError) to know when [ItemsProvider](cref:Meziantou.AspNetCore.Components.InfiniteScrolling{T}.ItemsProvider) throws while the user scrolls:

<!-- ref:../../../samples/BlazorAppSample/Documentation/InfiniteScrollingOnErrorExample.razor;format=md-fenced-code-block -->
```razor
<InfiniteScrolling @ref="list" ItemsProvider="GetItems" OnError="exception => error = exception.Message">
    <ItemTemplate Context="item">
        <div>Item @item</div>
    </ItemTemplate>
</InfiniteScrolling>

@if (error is not null)
{
    <p>Cannot load the items: @error</p>
    <button @onclick="Retry">Start again</button>
}

@code {
    private InfiniteScrolling<int>? list;
    private string? error;

    private Task<IEnumerable<int>> GetItems(InfiniteScrollingItemsProviderRequest request)
    {
        if (request.StartIndex >= 100)
            throw new InvalidOperationException("The server is not available");

        return Task.FromResult(Enumerable.Range(request.StartIndex, 20));
    }

    private async Task Retry()
    {
        error = null;
        try
        {
            await list!.RefreshDataAsync();
        }
        catch (Exception ex)
        {
            // The errors of RefreshDataAsync go to its caller, not to OnError
            error = ex.Message;
        }
    }
}
```
<!-- endref -->

- The loaded items stay displayed, and none of the items of the failed request is added. The same request is made again when the user scrolls away from the end of the list and back.
- Without [OnError](cref:Meziantou.AspNetCore.Components.InfiniteScrolling{T}.OnError), the exception goes to the closest `ErrorBoundary`, which replaces the list with its error content. Without an `ErrorBoundary`, it is an unhandled exception: with Blazor Server, it ends the circuit.
- [RefreshDataAsync](cref:Meziantou.AspNetCore.Components.InfiniteScrolling{T}.RefreshDataAsync) throws the exception to its caller instead.
- The exceptions of a request that was canceled, because the list was reset or the component was disposed, are ignored.

## In a table or a scrollable container

The component renders an element after the last item to detect when the end is visible. It is a `<div>` by default; set [LastItemIndicatorElement](cref:Meziantou.AspNetCore.Components.InfiniteScrolling{T}.LastItemIndicatorElement) when the items are in an element that only accepts some children, such as `tr` in a `<table>`. Items are loaded when this element is visible on the screen. A scrollable container hides it until the user reaches the end of the list, so the component also works in a container, vertically or horizontally. The items of a container that is below the visible part of the page are only loaded once the user scrolls to it.

<!-- ref:../../../samples/BlazorAppSample/Pages/InfiniteScrollingContainersDemo.razor;format=md-fenced-code-block -->
```razor
@page "/infinite-scrolling-containers"

<h1>Infinite scrolling!</h1>

<h2>Vertical</h2>

<div style="overflow-y: scroll; max-height: 200px">
    <InfiniteScrolling ItemsProvider="GetItems">
        <ItemTemplate Context="item">
            <div>Item @item</div>
        </ItemTemplate>
        <LoadingTemplate>
            <div><span class="oi oi-reload spin"></span> Loading more items...</div>
        </LoadingTemplate>
    </InfiniteScrolling>
</div>

<h2>Horizontal</h2>

<div style="overflow-x: scroll; display: flex; flex-direction: row; max-width: 200px">
    <InfiniteScrolling ItemsProvider="GetItems">
        <ItemTemplate Context="item">
            <div>Item @item</div>
        </ItemTemplate>
        <LoadingTemplate>
            <div><span class="oi oi-reload spin"></span> Loading more items...</div>
        </LoadingTemplate>
    </InfiniteScrolling>
</div>

<h2>Table</h2>

<table style="overflow-y: scroll; max-height: 200px">
    <thead>
        <tr><th>Items</th></tr>
    </thead>
    <InfiniteScrolling ItemsProvider="GetItems" LastItemIndicatorElement="tr">
        <ItemTemplate Context="item">
            <tr><td>Item @item</td></tr>
        </ItemTemplate>
        <LoadingTemplate>
            <tr><td><span class="oi oi-reload spin"></span> Loading more items...</td></tr>
        </LoadingTemplate>
    </InfiniteScrolling>
</table>


@code {
    async Task<IEnumerable<int>> GetItems(InfiniteScrollingItemsProviderRequest request)
    {
        await Task.Delay(100);
        if (request.StartIndex > 50)
            return Enumerable.Empty<int>();

        return Enumerable.Range(request.StartIndex, 10);
    }
}
```
<!-- endref -->
