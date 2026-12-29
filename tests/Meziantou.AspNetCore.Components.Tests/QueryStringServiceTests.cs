using Meziantou.AspNetCore.Components.Tests.TestComponents;
using Meziantou.AspNetCore.Testing;
using Meziantou.AspNetCore.Testing.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace Meziantou.AspNetCore.Components.Tests;

public sealed class QueryStringServiceTests
{
    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager(string uri) => Initialize("https://example.com/", uri);

        public string? NavigatedTo { get; private set; }

        protected override void NavigateToCore(string uri, NavigationOptions options) => NavigatedTo = uri;
    }

    private sealed class TestComponent : ComponentBase
    {
        [Parameter, SupplyParameterFromQuery] public string? Search { get; set; }

        [Parameter, SupplyParameterFromQuery] public int Page { get; set; }

        [Parameter, SupplyParameterFromQuery] public DayOfWeek Day { get; set; }

        [Parameter, SupplyParameterFromQuery] public DateTime? When { get; set; }

        [Parameter, SupplyParameterFromQuery] public bool Enabled { get; set; }

        // Assigning parameters from inside the component keeps BL0005 happy. Populating them from the outside is
        // exactly what QueryStringService does, which is what these tests exercise.
        public static TestComponent Create(string? search = null, int page = 0, DayOfWeek day = default, DateTime? when = null, bool enabled = false)
            => new() { Search = search, Page = page, Day = day, When = when, Enabled = enabled };
    }

    private static (QueryStringService Service, TestNavigationManager Navigation) Create(string uri)
    {
        var navigation = new TestNavigationManager(uri);
        return (new QueryStringService(navigation, jsRuntime: null!), navigation);
    }

    [Fact]
    public void ReadsPlainValuesWithoutJsonQuoting()
    {
        var (service, _) = Create("https://example.com/?Search=hello&Page=42&Day=Monday&When=2024-01-02&Enabled=true");
        var component = new TestComponent();

        service.SetParametersFromQueryString(component);

        Assert.Equal("hello", component.Search);
        Assert.Equal(42, component.Page);
        Assert.Equal(DayOfWeek.Monday, component.Day);
        Assert.Equal(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Unspecified), component.When);
        Assert.True(component.Enabled);
    }

    [Theory]
    [InlineData("https://example.com/?Page=abc")]
    [InlineData("https://example.com/?Day=NotADay")]
    [InlineData("https://example.com/?When=not-a-date")]
    public void UnparsableValuesLeaveThePropertyUntouchedInsteadOfThrowing(string uri)
    {
        // The query string is user-controlled and this runs from OnInitialized, so throwing here tears down the circuit
        var (service, _) = Create(uri);
        var component = TestComponent.Create(page: 7, day: DayOfWeek.Friday);

        service.SetParametersFromQueryString(component);

        Assert.Equal(7, component.Page);
        Assert.Equal(DayOfWeek.Friday, component.Day);
        Assert.Null(component.When);
    }

    [Fact]
    public void MissingParametersLeaveThePropertiesUntouched()
    {
        var (service, _) = Create("https://example.com/");
        var component = TestComponent.Create(page: 7);

        service.SetParametersFromQueryString(component);

        Assert.Equal(7, component.Page);
    }

    [Fact]
    public void EmptyValueResetsToTheDefault()
    {
        var (service, _) = Create("https://example.com/?Page=&When=");
        var component = TestComponent.Create(page: 7, when: DateTime.UtcNow);

        service.SetParametersFromQueryString(component);

        Assert.Equal(0, component.Page);
        Assert.Null(component.When);
    }

    [Fact]
    public async Task WritesPlainValuesAndRoundTrips()
    {
        var (service, navigation) = Create("https://example.com/page");
        var component = TestComponent.Create(search: "hello", page: 42, day: DayOfWeek.Monday, enabled: true);

        await service.UpdateQueryString(component);

        Assert.NotNull(navigation.NavigatedTo);
        Assert.Contains("Day=Monday", navigation.NavigatedTo);
        Assert.Contains("Page=42", navigation.NavigatedTo);
        Assert.DoesNotContain("%22", navigation.NavigatedTo);

        var (readBack, _) = Create(navigation.NavigatedTo);
        var target = new TestComponent();
        readBack.SetParametersFromQueryString(target);

        Assert.Equal("hello", target.Search);
        Assert.Equal(42, target.Page);
        Assert.Equal(DayOfWeek.Monday, target.Day);
        Assert.True(target.Enabled);
    }

    [Fact]
    public async Task TheFragmentIsPreserved()
    {
        var (service, navigation) = Create("https://example.com/page#section");
        var component = TestComponent.Create(page: 3);

        await service.UpdateQueryString(component);

        Assert.Contains("#section", navigation.NavigatedTo);
        Assert.Contains("Page=3", navigation.NavigatedTo);
    }

    [Fact]
    public void UpdateUrlUsingParametersSupportsTypesTheFrameworkRejects()
    {
        // GetUriWithQueryParameters throws for values it does not know, such as enums
        var navigation = new TestNavigationManager("https://example.com/page");
        var component = TestComponent.Create(day: DayOfWeek.Monday, page: 5);

        navigation.UpdateUrlUsingParameters(component);

        Assert.Contains("Day=Monday", navigation.NavigatedTo);
        Assert.Contains("Page=5", navigation.NavigatedTo);
    }

    [Fact]
    public async Task Interactive_ReadsTheQueryStringAndReplacesTheUrl()
    {
        // The page runs JavaScript: UpdateQueryString calls history.replaceState of the page
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        host.Services.AddQueryStringParameters();
        await host.NavigateAsync("?page=3&sort=name");
        var page = await host.RenderAsync<QueryStringPage>();
        Assert.Equal("Page 3", page.Find("#page").TextContent);

        await page.GetByRole("button", "Next").ClickAsync();

        Assert.Equal("Page 4", page.Find("#page").TextContent);
        Assert.Equal("https://localhost/?page=4&sort=name", host.BrowsingContext.Window.Location.Href);
        Assert.Empty(host.ScriptErrors);
    }

    private sealed class ArrayComponent : ComponentBase
    {
        [Parameter, SupplyParameterFromQuery] public string[]? Tags { get; set; }

        [Parameter, SupplyParameterFromQuery] public int[]? Numbers { get; set; }

        [Parameter, SupplyParameterFromQuery] public double?[]? Values { get; set; }

        [Parameter, SupplyParameterFromQuery] public DateOnly[]? Dates { get; set; }

        [Parameter, SupplyParameterFromQuery] public TimeOnly[]? Times { get; set; }

        [Parameter, SupplyParameterFromQuery] public DateTime[]? Instants { get; set; }

        [Parameter, SupplyParameterFromQuery] public Guid[]? Ids { get; set; }

        [Parameter, SupplyParameterFromQuery] public bool[]? Flags { get; set; }

        [Parameter, SupplyParameterFromQuery] public DayOfWeek[]? Days { get; set; }

        [Parameter, SupplyParameterFromQuery] public IReadOnlyList<DayOfWeek>? DayList { get; set; }

        [Parameter, SupplyParameterFromQuery] public List<int>? NumberList { get; set; }

        public static ArrayComponent Create() => new()
        {
            Tags = ["x", "y z", "a&b"],
            Numbers = [1, -2],
            Values = [1.5, null],
            Dates = [new DateOnly(2024, 1, 2)],
            Times = [new TimeOnly(1, 2)],
            Instants = [new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Unspecified)],
            Ids = [Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301")],
            Flags = [true, false],
            Days = [DayOfWeek.Friday, DayOfWeek.Monday],
            DayList = [DayOfWeek.Friday, DayOfWeek.Monday],
            NumberList = [1, 2],
        };

        public static ArrayComponent CreateEmpty() => new() { Tags = [] };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArraysRoundTrip(bool useNavigationManager)
    {
        var (service, navigation) = Create("https://example.com/page?Tags=previous&other=1");
        if (useNavigationManager)
        {
            navigation.UpdateUrlUsingParameters(ArrayComponent.Create());
        }
        else
        {
            await service.UpdateQueryString(ArrayComponent.Create());
        }

        Assert.NotNull(navigation.NavigatedTo);
        Assert.Equal(["x", "y%20z", "a%26b"], navigation.NavigatedTo[(navigation.NavigatedTo.IndexOf('?', StringComparison.Ordinal) + 1)..].Split('&').Where(parameter => parameter.StartsWith("Tags=", StringComparison.Ordinal)).Select(parameter => parameter["Tags=".Length..]));
        Assert.Contains("Days=Friday&Days=Monday", navigation.NavigatedTo);
        Assert.Contains("DayList=Friday&DayList=Monday", navigation.NavigatedTo);
        Assert.Contains("NumberList=1&NumberList=2", navigation.NavigatedTo);
        Assert.Contains("other=1", navigation.NavigatedTo);
        Assert.DoesNotContain("previous", navigation.NavigatedTo);

        var (readBack, _) = Create(navigation.NavigatedTo);
        var target = new ArrayComponent();
        readBack.SetParametersFromQueryString(target);
        var expected = ArrayComponent.Create();
        Assert.Equal(expected.Tags, target.Tags);
        Assert.Equal(expected.Numbers, target.Numbers);
        // The NavigationManager does not write the null items
        Assert.Equal(useNavigationManager ? [1.5] : expected.Values, target.Values);
        Assert.Equal(expected.Dates, target.Dates);
        Assert.Equal(expected.Times, target.Times);
        Assert.Equal(expected.Instants, target.Instants);
        Assert.Equal(expected.Ids, target.Ids);
        Assert.Equal(expected.Flags, target.Flags);
        Assert.Equal(expected.Days, target.Days);
    }

    [Fact]
    public async Task AnEmptyArrayRemovesTheParameter()
    {
        var (service, navigation) = Create("https://example.com/page?Tags=a&Tags=b&other=1");
        await service.UpdateQueryString(ArrayComponent.CreateEmpty());
        Assert.Equal("https://example.com/page?other=1", navigation.NavigatedTo);
    }

    [Fact]
    public void AnInvalidItemLeavesTheArrayUntouched()
    {
        var (service, _) = Create("https://example.com/page?Tags=a&Numbers=1&Numbers=b");
        var component = ArrayComponent.Create();
        service.SetParametersFromQueryString(component);
        Assert.Equal(["a"], component.Tags);
        Assert.Equal([1, -2], component.Numbers);
    }

    [Fact]
    public async Task Interactive_SuccessiveUpdatesKeepAllTheParameters()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        host.Services.AddQueryStringParameters();
        await host.NavigateAsync("?a=0&other=x%20y&b=0&b=1#section");
        var page = await host.RenderAsync<QueryStringComponentsPage>();
        await page.GetByRole("button", "Set state").ClickAsync();

        await page.GetByRole("button", "A in place").ClickAsync();
        await page.GetByRole("button", "B in place").ClickAsync();
        await host.WaitForAssertionAsync(() => Assert.Equal("https://localhost/?a=1&other=x%20y&B=2&B=3#section", host.BrowsingContext.Window.Location.Href));

        // Blazor stores the state of the navigation in the history entry
        await page.GetByRole("button", "Read state").ClickAsync();
        await host.WaitForAssertionAsync(() => Assert.Equal("initial state", page.Find("#state").TextContent));

        // The navigation starts from the URL of the browser, which the NavigationManager does not know
        await page.GetByRole("button", "A navigate").ClickAsync();
        await host.WaitForAssertionAsync(() => Assert.Equal("https://localhost/?a=2&other=x%20y&B=2&B=3#section", host.NavigationManager.Uri));
        Assert.Empty(host.ScriptErrors);
    }

#pragma warning disable BL0016 // The methods are the implementation of the JavaScript runtime
    // Runs the functions of QueryString.js as a browser that is slower than the script: the test decides when a call completes
    private sealed class FakeBrowser(string url) : IJSRuntime, IJSObjectReference
    {
        public string Url { get; private set; } = url;

        public TaskCompletionSource? DisposeModule { get; set; }

        public Action? UrlReplaced { get; set; }

        public ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] TValue>(string identifier, object?[]? args)
            => Run<TValue>(identifier, CancellationToken.None);

        public ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => Run<TValue>(identifier, cancellationToken);

        private ValueTask<TValue> Run<TValue>(string identifier, CancellationToken cancellationToken)
        {
            object? result = null;
            switch (identifier)
            {
                case "import":
                    result = this;
                    break;

                case "getUrl":
                    result = Url;
                    break;

                case "updateQueryString":
                    Url += "&inplace=1";
                    UrlReplaced?.Invoke();
                    break;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult((TValue)result!);
        }

        public ValueTask DisposeAsync() => DisposeModule is null ? default : new ValueTask(DisposeModule.Task);
    }
#pragma warning restore BL0016

    [Fact]
    public async Task ANavigationWaitsForTheUpdateInPlace()
    {
        var navigation = new TestNavigationManager("https://example.com/?other=1");
        await using var browser = new FakeBrowser(navigation.Uri) { DisposeModule = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var service = new QueryStringService(navigation, browser);

        // The URL of the browser is already replaced, but the first call is not completed
        var updateInPlace = service.UpdateQueryString(TestComponent.Create(), reloadPage: false).AsTask();
        Assert.Equal("https://example.com/?other=1&inplace=1", browser.Url);
        Assert.False(updateInPlace.IsCompleted);

        var navigate = service.UpdateQueryString(TestComponent.Create(page: 2)).AsTask();
        browser.DisposeModule.SetResult();
        await updateInPlace;
        await navigate;

        Assert.Contains("inplace=1", navigation.NavigatedTo);
        Assert.Contains("Page=2", navigation.NavigatedTo);
    }

    [Fact]
    public async Task ANavigationKeepsTheUpdateInPlaceThatIsCanceledTooLate()
    {
        using var cts = new CancellationTokenSource();
        var navigation = new TestNavigationManager("https://example.com/?other=1");
        await using var browser = new FakeBrowser(navigation.Uri) { UrlReplaced = cts.Cancel };
        var service = new QueryStringService(navigation, browser);

        await service.UpdateQueryString(TestComponent.Create(), reloadPage: false, cts.Token);
        await service.UpdateQueryString(TestComponent.Create(page: 2));

        Assert.Contains("inplace=1", navigation.NavigatedTo);
        Assert.Contains("Page=2", navigation.NavigatedTo);
    }

    [Fact]
    public async Task UpdateQueryString_ManyParameters_AreWrittenOnce()
    {
        const int ParameterCount = 4000;
        var (service, navigation) = Create("https://example.com/page?" + string.Join('&', Enumerable.Repeat("a", ParameterCount)) + "&b=%26&Page=3#title");
        var before = GC.GetAllocatedBytesForCurrentThread();
        await service.UpdateQueryString(TestComponent.Create(page: 2));

        // The URL has 12,000 characters
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000_000);
        Assert.NotNull(navigation.NavigatedTo);
        Assert.Equal(ParameterCount, navigation.NavigatedTo.Split("a=").Length - 1);
        Assert.Contains("&b=%26&Page=2", navigation.NavigatedTo);
        Assert.EndsWith("#title", navigation.NavigatedTo);
    }
}
