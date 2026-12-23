using Meziantou.AspNetCore.Components.Tests.TestComponents;
using Meziantou.AspNetCore.Testing.Components;

namespace Meziantou.AspNetCore.Components.Tests;

public sealed class AnchorNavigationTests
{
    [Fact]
    public async Task ScrollsToTheElementOfTheFragment()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        var page = await host.RenderAsync<AnchorPage>();
        Assert.Equal(0, host.BrowsingContext.Window.ScrollY);

        // The module scrolls the element into view, smoothly
        await host.NavigateAsync("#target");
        await host.WaitForAssertionAsync(() => Assert.Equal(0, page.Find("#target").GetBoundingClientRect().Top, 1.0));
        Assert.Empty(host.ScriptErrors);
    }

    [Fact]
    public async Task ScrollsToTheFragmentOfTheFirstUrl()
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        await host.NavigateAsync("#target:~:text=Target");
        var page = await host.RenderAsync<AnchorPage>();

        await host.WaitForAssertionAsync(() => Assert.Equal(0, page.Find("#target").GetBoundingClientRect().Top, 1.0));
    }

    [Theory]
    [InlineData("#café", "café")]
    [InlineData("#caf%C3%A9", "café")]
    [InlineData("#a b", "a b")]
    [InlineData("#a%20b", "a b")]
    [InlineData("#c%20d", "c%20d")] // The raw fragment comes before the decoded one
    [InlineData("#100%", "100%")]
    [InlineData("#100%25", "100%")]
    [InlineData("#svg", "svg")]
    public async Task ScrollsToAnEncodedFragment(string fragment, string id)
    {
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        await host.RenderAsync<AnchorPage>();

        await host.NavigateAsync(fragment);
        await host.WaitForAssertionAsync(() => Assert.Equal(0, host.Document.GetElementById(id)!.GetBoundingClientRect().Top, 1.0));
        Assert.Empty(host.ScriptErrors);
    }
}
