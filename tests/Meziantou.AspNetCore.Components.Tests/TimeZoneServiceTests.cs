using Meziantou.AspNetCore.Components.Tests.TestComponents;
using Meziantou.AspNetCore.Testing;
using Meziantou.AspNetCore.Testing.Components;
using Meziantou.Xunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace Meziantou.AspNetCore.Components.Tests;

public sealed class TimeZoneServiceTests
{
    [Fact]
    public async Task ReadsTheTimeZoneOfTheBrowser()
    {
        // The time zone comes from Intl.DateTimeFormat of the page; the offset at an instant comes from the time zone
        await using var host = InteractiveTestHosts.CreateWithJavaScript();
        host.Services.AddTimeZoneServices();
        var instant = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var page = await host.RenderAsync<TimeZonePage>(parameters => parameters.Add(c => c.Instant, instant));

        await page.GetByRole("button", "Detect").ClickAsync();

        var timeZoneId = page.Find("#timezone").TextContent;
        Assert.NotEmpty(timeZoneId);
        Assert.NotEqual("(unknown)", timeZoneId);
        Assert.Equal(TimeZoneInfo.FindSystemTimeZoneById(timeZoneId!).GetUtcOffset(instant).ToString(), page.Find("#offset").TextContent);
        Assert.Empty(host.ScriptErrors);
    }

    [Theory]
    [InlineData("Europe/Paris", "Europe/Paris")]
    [InlineData("Europe///Paris", "Europe/Paris")]
    [InlineData("Europe/Unknown", null)]
    [InlineData(null, null)]
    [SkipIf(TestOperatingSystems.Windows, TestGlobalizationMode.Invariant)] // Windows converts the IANA identifiers with ICU
    public async Task TheConsecutiveSlashesOfTheIdentifierAreIgnored(string? id, string? expectedId)
    {
        // Another identifier would be another time zone, which stays in memory
        await using var browser = new FakeBrowser(id);
        await using var service = new TimeZoneService(browser);
        var timeZone = await service.GetTimeZoneAsync();
        Assert.Equal(expectedId, timeZone?.Id);
        Assert.Same(expectedId is null ? null : TimeZoneInfo.FindSystemTimeZoneById(expectedId), timeZone);
    }

#pragma warning disable BL0016 // The parameters of the tests are not trimmed
    private sealed class FakeBrowser(string? timeZoneId) : IJSRuntime, IJSObjectReference
    {
        public ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => ValueTask.FromResult((TValue)(identifier is "import" ? this : (object?)timeZoneId)!);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#pragma warning restore BL0016
}
