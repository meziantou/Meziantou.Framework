namespace Meziantou.AspNetCore.Components.Tests;

public class LogHighlighterTests
{
    private static string Highlight(string str, params ILogHighlighter[] logHighlighters)
    {
        return LogHighlighter.Highlight(str, logHighlighters, "scope").Value;
    }

    [Fact]
    public void SingleMatchInMiddle()
    {
        var result = Highlight("a http://test.com b", new UrlLogHighlighter());
        Assert.Equal("a <a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='http://test.com'>http://test.com</a> b", result);
    }

    [Fact]
    public void SingleMatchAtEnd()
    {
        var result = Highlight("a http://test.com", new UrlLogHighlighter());
        Assert.Equal("a <a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='http://test.com'>http://test.com</a>", result);
    }

    [Fact]
    public void SingleMatchAtStart()
    {
        var result = Highlight("http://test.com b", new UrlLogHighlighter());
        Assert.Equal("<a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='http://test.com'>http://test.com</a> b", result);
    }

    [Fact]
    public void MultipleMatches()
    {
        var result = Highlight("a http://test.com 'sample' b", new UrlLogHighlighter(), new QuoteLogHighlighter());
        Assert.Equal("a <a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='http://test.com'>http://test.com</a> &#x27;<span scope class='log-message-match'>sample</span>&#x27; b", result);
    }

    [Fact]
    public void LongUrlDoesNotAllocateMemoryForEachCharacter()
    {
        // A regex with NonBacktracking allocates, and keeps, about 1 KB for each character of the URL
        var url = "http://test.com/" + new string('a', 40_000);
        var highlighter = new UrlLogHighlighter();

        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        var result = Assert.Single(highlighter.Process(url));
        allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;

        Assert.Equal(url, result.Link);
        Assert.InRange(allocatedBytes, 0, 5_000_000);
    }

    [Fact]
    public void MatchLocalhostUrl()
    {
        var result = Highlight("a http://localhost:5000/path b", new UrlLogHighlighter());
        Assert.Equal("a <a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='http://localhost:5000/path'>http://localhost:5000/path</a> b", result);
    }

    [Fact]
    public void MatchUrlWithTrailingPunctuation()
    {
        var result = Highlight("a http://test.com, b", new UrlLogHighlighter());
        Assert.Equal("a <a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='http://test.com'>http://test.com</a>, b", result);
    }

    [Theory]
    [InlineData("See https://example.com/docs.", "https://example.com/docs")]
    [InlineData("(see https://example.com/docs)", "https://example.com/docs")]
    [InlineData("(see https://example.com/docs).", "https://example.com/docs")]
    [InlineData("see https://example.com/a, b", "https://example.com/a")]
    [InlineData("http://test.com.", "http://test.com")]
    [InlineData("https://example.com/?a=1&b=2; c", "https://example.com/?a=1&b=2")]
    [InlineData("did you read https://example.com/?a=1?", "https://example.com/?a=1")]
    [InlineData("https://example.com/#section!", "https://example.com/#section")]
    [InlineData("https://example.com/a.b,c", "https://example.com/a.b,c")]
    [InlineData("https://example.com/a...", "https://example.com/a")]
    [InlineData("https://example.com/a/", "https://example.com/a/")]
    [InlineData("https://en.wikipedia.org/wiki/A_(b)", "https://en.wikipedia.org/wiki/A_(b)")]
    [InlineData("(https://en.wikipedia.org/wiki/A_(b))", "https://en.wikipedia.org/wiki/A_(b)")]
    [InlineData("(https://en.wikipedia.org/wiki/A_(b).)", "https://en.wikipedia.org/wiki/A_(b)")]
    [InlineData("[https://example.com/?a[0]=1&b[1]]", "https://example.com/?a[0]=1&b[1]")]
    [InlineData("{https://example.com/{id}}", "https://example.com/{id}")]
    [InlineData("[link](https://example.com/a)", "https://example.com/a")]
    [InlineData("http://[::1]", "http://[::1]")]
    [InlineData("http://[::1]:5000.", "http://[::1]:5000")]
    public void UrlDoesNotContainTheTrailingPunctuation(string text, string expectedUrl)
    {
        var result = Assert.Single(new UrlLogHighlighter().Process(text));
        Assert.Equal(expectedUrl, result.Link);
        Assert.Equal(expectedUrl, text.Substring(result.Index, result.Length));
    }

    [Theory]
    [InlineData("\u001b[7mX\u001b[0m", "color: var(--color-background);background-color: var(--color-log-foreground);")]
    [InlineData("\u001b[7;31mX\u001b[0m", "color: var(--color-background);background-color: rgb(205, 49, 49);")]
    [InlineData("\u001b[7;41mX\u001b[0m", "color: rgb(205, 49, 49);background-color: var(--color-log-foreground);")]
    [InlineData("\u001b[7;31;42mX\u001b[0m", "color: rgb(13, 188, 121);background-color: rgb(205, 49, 49);")]
    public void ParseAnsiInverse(string text, string expectedStyle)
    {
        Assert.Equal($"<span scope class='log-ansi' style='{expectedStyle}'>X</span>", Highlight(text));
    }

    [Fact]
    public void MatchesAndAnsiRunsThatOverlap()
    {
        // The first run contains two matches, and the second match ends in the next run
        var result = Highlight("\u001b[31mabcde\u001b[32mfgh\u001b[0mij", new FakeLogHighlighter(
            new LogHighlighterResult(1, 1, Priority: 0),
            new LogHighlighterResult(3, 4, Priority: 0),
            new LogHighlighterResult(7, 2, Priority: 0) { ReplacementText = "R" }));

        const string Match = "<span scope class='log-message-match'>";
        const string Red = "<span scope class='log-ansi' style='color: rgb(205, 49, 49);'>";
        const string Green = "<span scope class='log-ansi' style='color: rgb(13, 188, 121);'>";
        Assert.Equal($"{Red}a</span>{Match}{Red}b</span></span>{Red}c</span>{Match}{Red}de</span>{Green}fg</span></span>{Match}R</span>j", result);
    }

    [Fact]
    public void ManyTrailingCharactersAllocateLinearly()
    {
        // The URL was copied and parsed after each removed character, which allocated 6.5 GB for 80,000 characters
        GetAllocatedBytes(1_000);
        Assert.InRange(GetAllocatedBytes(80_000), 0, 1_000_000);

        static long GetAllocatedBytes(int length)
        {
            var text = "http://" + new string(')', length);
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Empty(new UrlLogHighlighter().Process(text));
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void ManyMatchesReadTheAnsiRunsOnce()
    {
        const int Count = 20_000;
        var text = string.Concat(Enumerable.Repeat("\u001b[31mhttp://a.b\u001b[0m ", Count));
        var result = Highlight(text, new UrlLogHighlighter());
        Assert.Equal(Count, result.Split("<a ").Length - 1);
        Assert.Equal(Count, result.Split("<span ").Length - 1);
    }

    [Fact]
    public void ParseAnsiColor()
    {
        var result = Highlight($"a \u001b[31mred\u001b[0m b");
        Assert.Equal("a <span scope class='log-ansi' style='color: rgb(205, 49, 49);'>red</span> b", result);
    }

    [Fact]
    public void ParseAnsiStylesWithPartialReset()
    {
        var result = Highlight($"\u001b[1;4mA\u001b[24mB\u001b[0m");
        Assert.Equal("<span scope class='log-ansi log-ansi-bold log-ansi-underline'>A</span><span scope class='log-ansi log-ansi-bold'>B</span>", result);
    }

    [Fact]
    public void ParseAnsiTrueColor()
    {
        var result = Highlight($"\u001b[38;2;100;200;50mX\u001b[0m");
        Assert.Equal("<span scope class='log-ansi' style='color: rgb(100, 200, 50);'>X</span>", result);
    }

    [Fact]
    public void IgnoreInvalidAnsiColorValues()
    {
        var result = Highlight($"\u001b[38;2;300;1;1mX");
        Assert.Equal("X", result);
    }

    [Fact]
    public void MatchUrlAcrossAnsiColorBoundary()
    {
        var result = Highlight($"a http://te\u001b[31mst.com/path\u001b[0m b", new UrlLogHighlighter());
        Assert.Equal("a <a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='http://test.com/path'>http://te<span scope class='log-ansi' style='color: rgb(205, 49, 49);'>st.com/path</span></a> b", result);
    }

    [Fact]
    public void LongInvalidUrlDoesNotTimeout()
    {
        var input = "http://test.com:" + new string('9', 200_000);
        var highlighter = new UrlLogHighlighter();
        var count = 0;

        var exception = Record.Exception(() =>
        {
            foreach (var _ in highlighter.Process(input))
            {
                count++;
            }
        });

        Assert.Null(exception);
        Assert.Equal(0, count);
    }

    [Fact]
    public void HigherPriorityWinsOverEarlierOverlappingMatch()
    {
        var result = Highlight("abcdefghij", new FakeLogHighlighter(
            new LogHighlighterResult(0, 6, Priority: 0) { Title = "low" },
            new LogHighlighterResult(2, 3, Priority: 100) { Title = "high" }));

        Assert.Equal("ab<span scope class='log-message-match' title='high'>cde</span>fghij", result);
    }

    [Fact]
    public void LowerPriorityNonOverlappingMatchIsKept()
    {
        var result = Highlight("abcdefghij", new FakeLogHighlighter(
            new LogHighlighterResult(0, 2, Priority: 0) { Title = "low" },
            new LogHighlighterResult(5, 3, Priority: 100) { Title = "high" }));

        Assert.Equal("<span scope class='log-message-match' title='low'>ab</span>cde<span scope class='log-message-match' title='high'>fgh</span>ij", result);
    }

    [Fact]
    public void EqualPriorityOverlapKeepsTheLongestMatchAtTheLowestIndex()
    {
        var result = Highlight("abcdefghij", new FakeLogHighlighter(
            new LogHighlighterResult(1, 2, Priority: 0) { Title = "short" },
            new LogHighlighterResult(0, 6, Priority: 0) { Title = "long" }));

        Assert.Equal("<span scope class='log-message-match' title='long'>abcdef</span>ghij", result);
    }

    [Fact]
    public void NonHttpLinkIsNotRenderedAsAnchor()
    {
        var result = Highlight("click me", new FakeLogHighlighter(
            new LogHighlighterResult(0, 5, Priority: 0) { Link = "javascript:alert(document.cookie)" }));

        Assert.Equal("<span scope class='log-message-match'>click</span> me", result);
    }

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("https://example.com")]
    [InlineData("HTTPS://example.com")]
    public void HttpLinkIsRenderedAsAnchor(string link)
    {
        var result = Highlight("click me", new FakeLogHighlighter(
            new LogHighlighterResult(0, 5, Priority: 0) { Link = link }));

        Assert.Equal($"<a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='{link}'>click</a> me", result);
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("not a url")]
    public void NonHttpSchemesFallBackToPlainHighlight(string link)
    {
        var result = Highlight("click me", new FakeLogHighlighter(
            new LogHighlighterResult(0, 5, Priority: 0) { Link = link }));

        Assert.Equal("<span scope class='log-message-match'>click</span> me", result);
    }

    [Theory]
    [InlineData(-3, 2)]
    [InlineData(3, 100)]
    [InlineData(0, 0)]
    [InlineData(0, -1)]
    [InlineData(int.MaxValue, 1)]
    public void OutOfRangeMatchesAreIgnored(int index, int length)
    {
        var result = Highlight("short", new FakeLogHighlighter(new LogHighlighterResult(index, length, Priority: 0)));
        Assert.Equal("short", result);
    }

    [Fact]
    public void NullHighlightersRendersPlainText()
    {
        Assert.Equal("a &lt;b&gt; c", LogHighlighter.Highlight("a <b> c", highlighters: null, "scope").Value);
    }

    [Fact]
    public void Documentation_CustomHighlighter()
    {
        var result = Highlight("Fixed in #42 and #7, see http://example.com", new IssueLogHighlighter(), new UrlLogHighlighter());
        Assert.Equal("Fixed in <a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='https://example.com/issues/42' title='Issue 42'>#42</a> and <a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='https://example.com/issues/7' title='Issue 7'>#7</a>, see <a scope class='log-message-match-link' target='_blank' rel='noopener noreferrer' href='http://example.com'>http://example.com</a>", result);
    }

    #region LogHighlighter_Custom
    // Turns "#42" into a link to issue 42
    public sealed class IssueLogHighlighter : ILogHighlighter
    {
        public IEnumerable<LogHighlighterResult> Process(string text)
        {
            var index = text.IndexOf('#', StringComparison.Ordinal);
            while (index >= 0)
            {
                var end = index + 1;
                while (end < text.Length && char.IsAsciiDigit(text[end]))
                {
                    end++;
                }

                if (end > index + 1)
                {
                    var number = text[(index + 1)..end];
                    yield return new LogHighlighterResult(index, end - index, Priority: 1)
                    {
                        Link = "https://example.com/issues/" + number,
                        Title = "Issue " + number,
                    };
                }

                index = text.IndexOf('#', end, StringComparison.Ordinal);
            }
        }
    }
    #endregion

    private sealed class FakeLogHighlighter(params LogHighlighterResult[] results) : ILogHighlighter
    {
        public IEnumerable<LogHighlighterResult> Process(string text) => results;
    }
}
