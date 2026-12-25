namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>The positions of the parse errors reported by <see cref="HtmlParserOptions.ParseErrorHandler"/>.</summary>
public sealed class ParseErrorTests
{
    private static List<string> Parse(string html)
    {
        var errors = new List<string>();
        HtmlDocumentParser.ParseDocument(html, new HtmlParserOptions { ParseErrorHandler = error => errors.Add(error.ToString()) });
        return errors;
    }

    [Fact]
    public void MaxElementCount_LimitsTheElementsCreatedByTheParser()
    {
        #region WebPlatform_MaxElementCount
        var options = new HtmlParserOptions { MaxElementCount = 1_000 };

        // Each paragraph recreates the open formatting elements: 100 x 100 elements from about 1,600 characters
        var html = "<p>" + string.Concat(Enumerable.Range(0, 100).Select(i => $"<b class={i}>")) + string.Concat(Enumerable.Repeat("<p>x", 100));
        Assert.Throws<HtmlParserLimitExceededException>(() => HtmlDocumentParser.ParseDocument(html, options));

        var body = HtmlDocumentParser.ParseDocument("").Body!;
        Assert.Throws<HtmlParserLimitExceededException>(() => new HtmlDocumentParser(options).ParseFragment(html, body));
        #endregion
    }

    [Fact]
    public void MaxElementCount_CountsTheImpliedElements()
    {
        // The parser creates head and body for the p element (the root html element of a document is not counted)
        var options = new HtmlParserOptions { MaxElementCount = 3 };
        Assert.Equal("<p>a</p>", HtmlDocumentParser.ParseDocument("<p>a", options).Body!.InnerHtml);
        Assert.Throws<HtmlParserLimitExceededException>(() => HtmlDocumentParser.ParseDocument("<p>a<b>", options));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HtmlParserOptions { MaxElementCount = -1 });
    }

    [Fact]
    public void MaxDepth_LimitsTheOpenElements()
    {
        #region WebPlatform_MaxDepth
        var options = new HtmlParserOptions { MaxDepth = 100 };

        // The elements that are not closed are nested in one another
        var html = string.Concat(Enumerable.Repeat("<div>", 101));
        Assert.Throws<HtmlParserLimitExceededException>(() => HtmlDocumentParser.ParseDocument(html, options));

        // The elements that are closed are not
        var siblings = string.Concat(Enumerable.Repeat("<div></div>", 101));
        Assert.Equal(siblings, HtmlDocumentParser.ParseDocument(siblings, options).Body!.InnerHtml);
        #endregion
    }

    [Fact]
    public void MaxDepth_AtTheLimit()
    {
        // The root html element is not counted: body and p are open in the document, and only p in the fragment
        Assert.Equal("<p>a</p>", HtmlDocumentParser.ParseDocument("<p>a", new HtmlParserOptions { MaxDepth = 2 }).Body!.InnerHtml);
        Assert.Throws<HtmlParserLimitExceededException>(() => HtmlDocumentParser.ParseDocument("<p>a", new HtmlParserOptions { MaxDepth = 1 }));

        var body = HtmlDocumentParser.ParseDocument("").Body!;
        Assert.Equal("<p>a</p>", new HtmlDocumentParser(new HtmlParserOptions { MaxDepth = 1 }).ParseFragment("<p>a", body).ToHtml());
        Assert.Throws<HtmlParserLimitExceededException>(() => new HtmlDocumentParser(new HtmlParserOptions { MaxDepth = 1 }).ParseFragment("<p><b>a", body));
        Assert.Equal("a", new HtmlDocumentParser(new HtmlParserOptions { MaxDepth = 0 }).ParseFragment("a", body).ToHtml());
        Assert.Throws<ArgumentOutOfRangeException>(() => new HtmlParserOptions { MaxDepth = -1 });
    }

    [Fact]
    public void MaxTotalAttributeLength_LimitsTheAttributesOfTheElements()
    {
        #region WebPlatform_MaxTotalAttributeLength
        var options = new HtmlParserOptions { MaxTotalAttributeLength = 10_000 };

        // Each paragraph recreates the b element with its title: 100 copies of 1,000 characters
        var html = "<p><b title='" + new string('x', 1_000) + "'>" + string.Concat(Enumerable.Repeat("<p>x", 100));
        Assert.Throws<HtmlParserLimitExceededException>(() => HtmlDocumentParser.ParseDocument(html, options));
        #endregion
    }

    [Fact]
    public void MaxTotalAttributeLength_AtTheLimit()
    {
        // The names and the values of the attributes of the two b elements: 2 x (5 + 3)
        const string Html = "<p><b title=abc>x<p>y";
        const string Expected = "<p><b title=\"abc\">x</b></p><p><b title=\"abc\">y</b></p>";
        Assert.Equal(Expected, HtmlDocumentParser.ParseDocument(Html, new HtmlParserOptions { MaxTotalAttributeLength = 16 }).Body!.InnerHtml);
        Assert.Throws<HtmlParserLimitExceededException>(() => HtmlDocumentParser.ParseDocument(Html, new HtmlParserOptions { MaxTotalAttributeLength = 15 }));

        var body = HtmlDocumentParser.ParseDocument("").Body!;
        Assert.Equal(Expected, new HtmlDocumentParser(new HtmlParserOptions { MaxTotalAttributeLength = 16 }).ParseFragment(Html, body).ToHtml());
        Assert.Throws<HtmlParserLimitExceededException>(() => new HtmlDocumentParser(new HtmlParserOptions { MaxTotalAttributeLength = 15 }).ParseFragment(Html, body));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HtmlParserOptions { MaxTotalAttributeLength = -1 });
    }

    [Fact]
    public void TreeBuilderErrors_AreReportedAtTheEndOfTheToken()
    {
        // The errors of the tree construction are at the last character of the token, the end-of-file errors at the end of the input
        Assert.Equal(["(1,6): expected-doctype-but-got-other", "(1,15): unexpected-end-tag", "(1,16): eof-in-body"], Parse("<html><b></div>"));
    }

    [Fact]
    public void TreeBuilderErrors_CharactersBeforeATag()
    {
        // The characters end before the tag that follows them
        Assert.Equal(["(2,2): unexpected-token-after-after-body"], Parse("<!DOCTYPE html><body></body></html>\nab<p>"));
    }

    [Fact]
    public void TreeBuilderErrors_TableText_AreReportedWhenTheCharactersAreProcessed()
    {
        // The pending table characters are processed when the next token is not a character
        Assert.Equal(["(2,6): unexpected-character-in-table"], Parse("<!DOCTYPE html><table>\nab<tr></table>"));
    }

    [Fact]
    public void TokenizerErrors_AreReportedAtTheCharacter()
    {
        // The tokenizer reports the NULL character, then the "in body" insertion mode ignores it (another parse error)
        Assert.Equal(["(1,21): unexpected-null-character", "(1,21): unexpected-null-character"], Parse("<!DOCTYPE html><p>ab\0"));
    }

    [Theory]
    [InlineData("<p>a\r\nb\0\rc\u0001\nd\r\n\0<b>\r</p>")]
    [InlineData("<!DOCTYPE html><table>\r\nab\u0001<p\u0001>\rcd\0<tr\0></table>\r")]
    [InlineData("\r\n\r\n\u0001\r\r\0\n\n<p a\u0001=\"\r\n\u0001\">\u0001\r")]
    public void Errors_HaveTheLineAndColumnOfTheirOffset(string html)
    {
        // The positions are computed incrementally: they match a computation from the start of the input, including for
        // the errors reported before the position of the previous error
        var errors = new List<HtmlParseError>();
        HtmlDocumentParser.ParseDocument(html, new HtmlParserOptions { ParseErrorHandler = errors.Add });

        Assert.Contains(errors, error => error.Line > 2);
        foreach (var error in errors)
        {
            var line = 1;
            var column = 1;
            for (var i = 0; i < Math.Min(error.Offset, html.Length); i++)
            {
                if (html[i] == '\n' || (html[i] == '\r' && (i + 1 >= html.Length || html[i + 1] != '\n')))
                {
                    line++;
                    column = 1;
                }
                else if (html[i] != '\r')
                {
                    column++;
                }
            }

            Assert.Equal((line, column), (error.Line, error.Column));
        }
    }

    [Theory]
    [InlineData("<!DOCTYPE html><svg><a\u00E9></a\u00E9></svg>")]
    [InlineData("<!DOCTYPE html><svg><A\u00E9></a\u00E9></svg>")]
    [InlineData("<!DOCTYPE html><svg><a\u00E9></a\u00C9></svg>", "(1,29): unexpected-end-tag", "(1,29): unexpected-end-tag", "(1,35): unexpected-end-tag")]
    public void ForeignElement_NonAsciiName(string html, params string[] errors)
        => Assert.Equal(errors, Parse(html));

    [Fact]
    public void Documentation_ParseErrors()
    {
        #region WebPlatform_ParseErrors
        var errors = new List<HtmlParseError>();
        var document = HtmlDocumentParser.ParseDocument("<p>Unclosed <b>bold</p>", new HtmlParserOptions
        {
            ParseErrorHandler = errors.Add,
        });

        // The errors are reported, and the document is built as a browser builds it
        Assert.Equal("<p>Unclosed <b>bold</b></p>", document.Body!.InnerHtml);
        Assert.Equal(["(1,3): expected-doctype-but-got-other", "(1,23): unexpected-end-tag"], errors.Select(error => error.ToString()));
        Assert.Equal((1, 3), (errors[0].Line, errors[0].Column));
        #endregion
    }
}
