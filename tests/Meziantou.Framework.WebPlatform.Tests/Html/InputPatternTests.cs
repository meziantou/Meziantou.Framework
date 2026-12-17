using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>https://html.spec.whatwg.org/multipage/input.html#the-pattern-attribute</summary>
public sealed class InputPatternTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();

    public void Dispose() => _contexts.Dispose();

    private bool IsPatternMismatch(string pattern, string value)
    {
        var context = _contexts.Create(new BrowsingContextOptions());
        var document = context.Navigate(_ => "<input>");
        var input = (HtmlInputElement)document.QuerySelector("input")!;
        input.SetAttribute("pattern", pattern);
        input.Value = value;
        return input.Validity.PatternMismatch;
    }

    [Theory]
    [InlineData("[a-z]+", "abc", false)]
    [InlineData("[a-z]+", "abc1", true)]
    [InlineData("a|b", "ab", true)] // The pattern is anchored as a whole: ^(?:a|b)$
    [InlineData(@"[\p{L}--[a-z]]+", "ÉA", false)] // Class set subtraction
    [InlineData(@"[\p{L}--[a-z]]+", "Éa", true)]
    [InlineData(@"[\w&&\d]+", "123", false)] // Class set intersection
    [InlineData(@"[\w&&\d]+", "12a", true)]
    [InlineData(@"[\q{abc|d}]+", "abcd", false)] // String literals in a class
    [InlineData(@"[\q{abc|d}]+", "ab", true)]
    [InlineData(@"[[a-c][x-z]]+", "axbz", false)] // Nested classes
    [InlineData(@"[[a-c][x-z]]+", "ad", true)]
    [InlineData(@"[\p{ASCII_Hex_Digit}--[Ff]]+", "0123456789abcdeABCDE", false)]
    [InlineData(@"[\p{ASCII_Hex_Digit}--[Ff]]+", "0f", true)]
    [InlineData(@"\p{AHex}+", "ｆ", true)]
    [InlineData(@"\p{Hex_Digit}+", "ｆ", false)]
    [InlineData(@"\d+", "٣", true)] // \d only matches ASCII digits
    [InlineData(@"\w+", "é", true)] // \w only matches ASCII word characters
    public void PatternUsesTheUnicodeSetsMode(string pattern, string value, bool mismatch)
    {
        Assert.Equal(mismatch, IsPatternMismatch(pattern, value));
    }

    [Fact]
    public void PatternMatchesCodePoints()
    {
        var emoji = char.ConvertFromUtf32(0x1F600);
        Assert.False(IsPatternMismatch(".", emoji));
        Assert.True(IsPatternMismatch("..", emoji));
        Assert.False(IsPatternMismatch(@"[^a]", emoji));
    }

    [Theory]
    [InlineData(@"\m")] // Identity escapes are not allowed with the v flag
    [InlineData("[(]")] // ( ) [ ] { } / - | must be escaped in a class
    [InlineData("[a-]")]
    [InlineData("[a&&&b]")]
    [InlineData("a)(b")] // Invalid on its own, even though ^(?:a)(b)$ is valid
    [InlineData("(")]
    [InlineData("a{2,1}")]
    [InlineData(@"\p{Unknown}")]
    public void InvalidPatternIsIgnored(string pattern)
    {
        Assert.False(IsPatternMismatch(pattern, "anything"));
    }

    [Fact]
    public void LargePatternIsMatchedByTheNonBacktrackingEngine()
    {
        // With a match timeout, the non-backtracking engine of .NET does not find some matches of large patterns
        var pattern = "[0-9]*" + new string('9', 1_500);
        Assert.False(IsPatternMismatch(pattern, "1" + new string('9', 1_500)));
        Assert.True(IsPatternMismatch(pattern, "1" + new string('9', 1_499) + "8"));
    }

    [Fact(Timeout = 60_000)]
    public async Task PatternWithNestedQuantifiersIsMatchedInLinearTime()
    {
        await Task.Yield();
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();

        // Each match takes the whole timeout of a backtracking engine (1 s), and the budget of the document is not used
        var value = new string('a', 40) + "!";
        var context = _contexts.Create(new BrowsingContextOptions());
        var document = context.Navigate(_ => string.Concat(Enumerable.Repeat("<input pattern=\"(a+)+\" value=\"" + value + "\">", 100)) + "<input pattern=\"(a+)+\" value=\"aaa\">");
        var inputs = document.QuerySelectorAll("input").Cast<HtmlInputElement>().ToArray();
        Assert.All(inputs.SkipLast(1), input => Assert.True(input.Validity.PatternMismatch));
        Assert.False(inputs[^1].Validity.PatternMismatch);
        Assert.Equal(TimeSpan.FromSeconds(2), document.PatternMatchTimeBudget);
    }

    [Fact(Timeout = 60_000)]
    public async Task PatternMatchResultIsKeptUntilTheValueChanges()
    {
        await Task.Yield();
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();

        // "." needs a backtracking engine (it does not split surrogate pairs), so each match takes the whole timeout (1 s)
        var context = _contexts.Create(new BrowsingContextOptions());
        var document = context.Navigate(_ => "<input pattern=\"(.+)+x\">");
        document.PatternMatchTimeBudget = TimeSpan.FromHours(1);
        var input = (HtmlInputElement)document.QuerySelector("input")!;
        input.Value = new string('a', 40);
        for (var i = 0; i < 100; i++)
        {
            Assert.True(input.Validity.PatternMismatch);
        }

        input.Value = "abx";
        Assert.False(input.Validity.PatternMismatch);
        input.SetAttribute("pattern", "(.+)+y");
        Assert.True(input.Validity.PatternMismatch);
    }

    [Fact(Timeout = 60_000)]
    public async Task PatternMatchesShareTheTimeBudgetOfTheDocument()
    {
        await Task.Yield();
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();

        var value = new string('a', 40);
        var context = _contexts.Create(new BrowsingContextOptions());
        var document = context.Navigate(_ => "<input pattern=\".+\" value=\"abc\">" + string.Concat(Enumerable.Repeat("<input pattern=\"(.+)+x\" value=\"" + value + "\">", 100)));
        document.PatternMatchTimeBudget = TimeSpan.FromMilliseconds(10);
        var inputs = document.QuerySelectorAll("input").Cast<HtmlInputElement>().ToArray();
        Assert.False(inputs[0].Validity.PatternMismatch);
        Assert.Equal(100u, document.QuerySelectorAll("input:invalid").Length);
        Assert.True(document.PatternMatchTimeBudget <= TimeSpan.Zero);

        // When the budget is spent, the values that need a backtracking match do not match
        var input = (HtmlInputElement)document.CreateElement("input");
        input.SetAttribute("pattern", ".+");
        input.Value = "abc";
        Assert.True(input.Validity.PatternMismatch);
        input.SetAttribute("pattern", "[a-c]+");
        Assert.False(input.Validity.PatternMismatch);
    }
}
