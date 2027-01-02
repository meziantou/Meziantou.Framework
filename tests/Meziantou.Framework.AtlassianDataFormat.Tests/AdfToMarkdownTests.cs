using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meziantou.Framework.Markdown;

namespace Meziantou.Framework.AtlassianDataFormat.Tests;

public sealed class AdfToMarkdownTests
{
    private static void AssertMarkdown(string json, string expected, AdfToMarkdownOptions? options = null)
    {
        var actual = options is null
            ? AdfToMarkdown.Convert(json)
            : AdfToMarkdown.Convert(json, options);
        Assert.Equal(expected, actual);
    }

    private static void AssertNoRawHtml(string markdown) => AssertRawHtml(markdown);

    /// <summary>
    /// Asserts that CommonMark and GitHub Flavored Markdown read the raw HTML of <paramref name="expectedHtml"/> in the
    /// Markdown, and nothing else: the HTML blocks and the inline tags, in order.
    /// </summary>
    private static void AssertRawHtml(string markdown, params string[] expectedHtml)
    {
        foreach (var parseOptions in new[] { MarkdownParseOptions.Default, MarkdownParseOptions.GitHubFlavored, new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables }, new MarkdownParseOptions { Extensions = MarkdownExtensions.MarkdigAutolinks } })
        {
            var html = MarkdownSyntaxTree.ParseText(markdown, parseOptions).GetRoot().DescendantNodes()
                .Select(node => node switch
                {
                    MarkdownRawHtmlSyntax rawHtml => rawHtml.Html,
                    MarkdownHtmlBlockSyntax htmlBlock => htmlBlock.Html,
                    _ => null,
                })
                .OfType<string>()
                .ToArray();
            Assert.Equal(expectedHtml, html);
        }
    }

    /// <summary>Wraps top-level nodes in a document, so tests only carry the interesting JSON.</summary>
    private static string Doc(string content) => $$"""{"version":1,"type":"doc","content":[{{content}}]}""";

    private static string Paragraph(string content) => $$"""{"type":"paragraph","content":[{{content}}]}""";

    private static string Text(string text, string? marks = null)
        => marks is null
            ? $$"""{"type":"text","text":"{{text}}"}"""
            : $$"""{"type":"text","text":"{{text}}","marks":[{{marks}}]}""";

    [Fact]
    public void ReadmeExample_Convert()
    {
        #region AdfToMarkdown_Convert
        var json = """
            {
              "version": 1,
              "type": "doc",
              "content": [
                { "type": "heading", "attrs": { "level": 1 }, "content": [ { "type": "text", "text": "Title" } ] },
                { "type": "paragraph", "content": [ { "type": "text", "text": "Hello", "marks": [ { "type": "strong" } ] } ] }
              ]
            }
            """;

        var markdown = AdfToMarkdown.Convert(json);
        Assert.Equal("# Title\n\n**Hello**", markdown);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Options()
    {
        var json = """
            {
              "version": 1,
              "type": "doc",
              "content": [
                { "type": "heading", "attrs": { "level": 1 }, "content": [ { "type": "text", "text": "Title" } ] },
                { "type": "paragraph", "content": [ { "type": "text", "text": "Hello", "marks": [ { "type": "strong" } ] } ] }
              ]
            }
            """;

        #region AdfToMarkdown_Options
        var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions
        {
            PanelStyle = AdfPanelStyle.GitHubAlert,      // > [!WARNING]
            ExpandStyle = AdfExpandStyle.HtmlDetails,    // <details><summary>…</summary>
            TableStyle = AdfTableStyle.Auto,             // pipe table, or HTML when cells span rows/columns
            MediaRendering = AdfMediaRendering.Link,
            EmojiRendering = AdfEmojiRendering.ShortName,
            TaskListStyle = AdfTaskListStyle.Checkbox,
            DecisionListStyle = AdfDecisionListStyle.BulletList,
            UnknownNodeHandling = AdfUnknownNodeHandling.KeepContent,
            MentionFormat = "@{text}",
            StatusFormat = "**[{text}]**",
            DateFormat = "yyyy-MM-dd",
            HeadingStyle = AdfHeadingStyle.Atx,
            EmphasisMarker = AdfEmphasisMarker.Asterisk,
            CodeBlockStyle = AdfCodeBlockStyle.Fenced,
            LineBreakStyle = AdfLineBreakStyle.Backslash,
        });
        #endregion

        Assert.Equal("# Title\n\n**Hello**", markdown);
    }

    [Fact]
    public void ReadmeExample_Resolvers()
    {
        #region AdfToMarkdown_Resolvers
        var json = """
            {
              "version": 1,
              "type": "doc",
              "content": [
                { "type": "paragraph", "content": [ { "type": "mention", "attrs": { "id": "123" } } ] },
                {
                  "type": "mediaSingle",
                  "content": [ { "type": "media", "attrs": { "type": "file", "id": "abc", "collection": "files", "alt": "diagram.png" } } ]
                }
              ]
            }
            """;

        var displayNames = new Dictionary<string, string> { ["123"] = "Alex" };
        var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions
        {
            MediaUrlResolver = media => $"https://media.example.com/{media.Collection}/{media.Id}",
            MentionResolver = mention => displayNames.GetValueOrDefault(mention.Id),
        });

        Assert.Equal("@Alex\n\n![diagram.png](https://media.example.com/files/abc)", markdown);
        #endregion
    }

    [Fact]
    public void Documentation_JsonElement()
    {
        #region AdfToMarkdown_JsonElement
        // The body of a Jira issue, where the description is an ADF document
        using var issue = JsonDocument.Parse("""
            {
              "key": "ABC-1",
              "fields": {
                "description": {
                  "version": 1,
                  "type": "doc",
                  "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Steps to reproduce" } ] } ]
                }
              }
            }
            """);

        var description = issue.RootElement.GetProperty("fields").GetProperty("description");
        var markdown = AdfToMarkdown.Convert(description);
        Assert.Equal("Steps to reproduce", markdown);
        #endregion
    }

    [Fact]
    public void Documentation_Panels()
    {
        #region AdfToMarkdown_Panels
        var json = """
            {
              "version": 1,
              "type": "doc",
              "content": [
                {
                  "type": "panel",
                  "attrs": { "panelType": "warning" },
                  "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Back up first." } ] } ]
                }
              ]
            }
            """;

        Assert.Equal("> ⚠️ Back up first.", AdfToMarkdown.Convert(json));

        var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions { PanelStyle = AdfPanelStyle.GitHubAlert });
        Assert.Equal("> [!WARNING]\n> Back up first.", markdown);
        #endregion
    }

    [Fact]
    public void Documentation_Tables()
    {
        #region AdfToMarkdown_Tables
        var json = """
            {
              "version": 1,
              "type": "doc",
              "content": [
                {
                  "type": "table",
                  "content": [
                    {
                      "type": "tableRow",
                      "content": [
                        { "type": "tableHeader", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Name" } ] } ] },
                        { "type": "tableHeader", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Role" } ] } ] }
                      ]
                    },
                    {
                      "type": "tableRow",
                      "content": [
                        { "type": "tableCell", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Alex" } ] } ] },
                        { "type": "tableCell", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Developer" } ] } ] }
                      ]
                    }
                  ]
                }
              ]
            }
            """;

        Assert.Equal("| Name | Role |\n| --- | --- |\n| Alex | Developer |", AdfToMarkdown.Convert(json));
        #endregion
    }

    [Fact]
    public void Documentation_InlineNodes()
    {
        #region AdfToMarkdown_InlineNodes
        var json = """
            {
              "version": 1,
              "type": "doc",
              "content": [
                {
                  "type": "paragraph",
                  "content": [
                    { "type": "mention", "attrs": { "id": "557058:1", "text": "@Alex" } },
                    { "type": "text", "text": " moved it to " },
                    { "type": "status", "attrs": { "text": "In progress", "color": "blue" } },
                    { "type": "text", "text": " on " },
                    { "type": "date", "attrs": { "timestamp": "1767225600000" } }
                  ]
                }
              ]
            }
            """;

        Assert.Equal("@Alex moved it to `In progress` on 2026-01-01", AdfToMarkdown.Convert(json));

        var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions
        {
            MentionFormat = "[{text}](https://example.atlassian.net/people/{id})",
            StatusFormat = "**{text}** ({color})",
            DateFormat = "MMMM d, yyyy",
        });
        Assert.Equal("[Alex](https://example.atlassian.net/people/557058:1) moved it to **In progress** (blue) on January 1, 2026", markdown);
        #endregion
    }

    [Fact]
    public void Documentation_UnknownNodes()
    {
        #region AdfToMarkdown_UnknownNodes
        var json = """
            {
              "version": 1,
              "type": "doc",
              "content": [
                { "type": "paragraph", "content": [ { "type": "text", "text": "Before" } ] },
                { "type": "somethingNew", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Inside" } ] } ] }
              ]
            }
            """;

        // By default, the node and its content are dropped
        Assert.Equal("Before", AdfToMarkdown.Convert(json));

        var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions { UnknownNodeHandling = AdfUnknownNodeHandling.KeepContent });
        Assert.Equal("Before\n\nInside", markdown);

        Assert.Throws<AdfException>(() => AdfToMarkdown.Convert(json, new AdfToMarkdownOptions { UnknownNodeHandling = AdfUnknownNodeHandling.Throw }));
        #endregion
    }

    // --- Document ---

    [Fact]
    public void EmptyDocument()
    {
        AssertMarkdown("""{"version":1,"type":"doc","content":[]}""", "");
    }

    [Fact]
    public void PlainParagraph()
    {
        AssertMarkdown(Doc(Paragraph(Text("Hello world"))), "Hello world");
    }

    [Fact]
    public void EmptyParagraphIsDropped()
    {
        AssertMarkdown(
            Doc($$"""{{Paragraph(Text("a"))}},{"type":"paragraph"},{{Paragraph(Text("b"))}}"""),
            "a\n\nb");
    }

    [Fact]
    public void TwoParagraphsSeparatedByBlankLine()
    {
        AssertMarkdown(Doc($"{Paragraph(Text("one"))},{Paragraph(Text("two"))}"), "one\n\ntwo");
    }

    // --- Marks ---

    [Fact]
    public void Strong()
    {
        AssertMarkdown(Doc(Paragraph(Text("Hello", """{"type":"strong"}"""))), "**Hello**");
    }

    [Fact]
    public void Emphasis()
    {
        AssertMarkdown(Doc(Paragraph(Text("Hello", """{"type":"em"}"""))), "*Hello*");
    }

    [Fact]
    public void EmphasisWithUnderscoreMarker()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("Hello", """{"type":"em"}"""))),
            "_Hello_",
            new AdfToMarkdownOptions { EmphasisMarker = AdfEmphasisMarker.Underscore });
    }

    [Fact]
    public void Strike()
    {
        AssertMarkdown(Doc(Paragraph(Text("Hello", """{"type":"strike"}"""))), "~~Hello~~");
    }

    [Fact]
    public void InlineCode()
    {
        AssertMarkdown(Doc(Paragraph(Text("var x = 1;", """{"type":"code"}"""))), "`var x = 1;`");
    }

    [Fact]
    public void InlineCodeIsNotEscaped()
    {
        AssertMarkdown(Doc(Paragraph(Text("a*b", """{"type":"code"}"""))), "`a*b`");
    }

    [Fact]
    public void InlineCodeContainingBacktickUsesLongerFence()
    {
        AssertMarkdown(Doc(Paragraph(Text("a`b", """{"type":"code"}"""))), "``a`b``");
    }

    [Theory]
    [InlineData(" a ", "`  a  `")]
    [InlineData("`a", "`` `a ``")]
    [InlineData(" a", "` a`")]
    [InlineData(" ", "` `")]
    public void InlineCodeIsPaddedOnlyWhenTheParserWouldRemoveASpace(string text, string expected)
    {
        AssertMarkdown(Doc(Paragraph($"""{Text("x")},{Text(text, """{"type":"code"}""")},{Text("y")}""")), "x" + expected + "y");
    }

    [Fact]
    public void Link()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("Example", """{"type":"link","attrs":{"href":"https://example.com"}}"""))),
            "[Example](https://example.com)");
    }

    [Fact]
    public void LinkWithTitle()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("Example", """{"type":"link","attrs":{"href":"https://example.com","title":"Home"}}"""))),
            """[Example](https://example.com "Home")""");
    }

    [Fact]
    public void LinkWithSpaceInHrefIsPercentEncoded()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("Example", """{"type":"link","attrs":{"href":"https://example.com/a b"}}"""))),
            "[Example](https://example.com/a%20b)");
    }

    [Theory]
    [InlineData("https://example.com/(a", @"https://example.com/\(a")]
    [InlineData("https://example.com/(a)", "https://example.com/(a)")]
    [InlineData(@"C:\a\b", @"C:\\a\\b")]
    [InlineData("a\u00A0b`c", "a%C2%A0b%60c")]
    public void LinkHrefIsEscaped(string href, string expected)
    {
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfText { Text = "x", Marks = [new AdfLinkMark { Href = href }] }] }] };
        Assert.Equal("[x](" + expected + ")", document.ToMarkdown());
    }

    [Theory]
    [InlineData("img src=x onerror=alert(1)", "img%20src=x%20onerror=alert(1)")]
    [InlineData("img src=x\nonerror=alert(1)", "img%20src=x%0Aonerror=alert(1)")]
    [InlineData("x><img src=x onerror=alert(1)>", "x%3E%3Cimg%20src=x%20onerror=alert(1)%3E")]
    public void LinkHrefIsNotReadAsHtmlWhenTheLinkIsNotRead(string href, string expected)
    {
        // There are no links in links: the destination of the outer one is read as text
        var link = new AdfLinkMark { Href = href };
        var mention = new AdfMention { Id = "1", Text = "b", Marks = [link] };
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfText { Text = "a ", Marks = [link] }, mention] }] };
        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { MentionFormat = "[{text}](https://example.com/)" });
        Assert.Equal("[a [b](https://example.com/)](" + expected + ")", markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void LinkTitleIsWrittenOnOneLineWithoutHtml()
    {
        const string Title = "a\n\n<img src=x onerror=alert(1)> `b` [c] | &amp;";
        var link = new AdfLinkMark { Href = "https://example.com", Title = Title };
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfText { Text = "x", Marks = [link] }] }] };
        var markdown = document.ToMarkdown();
        Assert.Equal("""[x](https://example.com "a&#10;&#10;&lt;img src=x onerror=alert(1)&gt; &#96;b&#96; \[c\] \| &amp;amp;")""", markdown);
        AssertNoRawHtml(markdown);
        Assert.Equal(Title, MarkdownSyntaxTree.ParseText(markdown).GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Single().Title);
    }

    [Theory]
    [InlineData(32, false)]
    [InlineData(33, true)]
    public void LinkHrefParenthesesNestedMoreThan32TimesAreEscaped(int depth, bool escaped)
    {
        // cmark ends a destination at the 33rd nested parenthesis: the link would not be read
        var href = "https://example.com/" + new string('(', depth) + "x" + new string(')', depth);
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfText { Text = "a", Marks = [new AdfLinkMark { Href = href }] }] }] };
        var markdown = document.ToMarkdown();
        var destination = escaped ? href.Replace("(", @"\(", StringComparison.Ordinal).Replace(")", @"\)", StringComparison.Ordinal) : href;
        Assert.Equal("[a](" + destination + ")", markdown);
        Assert.Equal(href, MarkdownSyntaxTree.ParseText(markdown).GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Single().Destination);
    }

    [Fact]
    public void LinkWithTitleAndEmptyHref()
    {
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfText { Text = "x", Marks = [new AdfLinkMark { Href = "", Title = "t" }] }] }] };
        Assert.Equal("""[x](<> "t")""", document.ToMarkdown());
    }

    [Fact]
    public void StrongAndEmphasisAreNestedInSchemaOrder()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("Hello", """{"type":"strong"},{"type":"em"}"""))),
            "***Hello***");
    }

    [Fact]
    public void MarkOrderInTheDocumentDoesNotChangeTheOutput()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("Hello", """{"type":"em"},{"type":"strong"}"""))),
            "***Hello***");
    }

    [Fact]
    public void CodeCombinedWithLinkPutsTheLinkOutside()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("code", """{"type":"code"},{"type":"link","attrs":{"href":"https://example.com"}}"""))),
            "[`code`](https://example.com)");
    }

    [Fact]
    public void AdjacentTextNodesWithTheSameMarksAreMerged()
    {
        AssertMarkdown(
            Doc(Paragraph($"""{Text("Hello ", """{"type":"strong"}""")},{Text("world", """{"type":"strong"}""")}""")),
            "**Hello world**");
    }

    [Fact]
    public void TrailingSpaceIsMovedOutsideTheEmphasis()
    {
        AssertMarkdown(
            Doc(Paragraph($"""{Text("Hello ", """{"type":"strong"}""")},{Text("world")}""")),
            "**Hello** world");
    }

    [Fact]
    public void SubscriptAndSuperscript()
    {
        AssertMarkdown(
            Doc(Paragraph($"""{Text("a", """{"type":"subsup","attrs":{"type":"sub"}}""")},{Text("b", """{"type":"subsup","attrs":{"type":"sup"}}""")}""")),
            "<sub>a</sub><sup>b</sup>");
    }

    [Fact]
    public void UnderlineAndColorsAreDropped()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("Hello", """{"type":"underline"},{"type":"textColor","attrs":{"color":"#ff0000"}}"""))),
            "Hello");
    }

    // --- Escaping ---

    [Fact]
    public void MarkdownSpecialCharactersAreEscaped()
    {
        AssertMarkdown(Doc(Paragraph(Text("a*b[c]d"))), @"a\*b\[c\]d");
    }

    [Fact]
    public void UnderscoreInsideAWordIsNotEscaped()
    {
        AssertMarkdown(Doc(Paragraph(Text("snake_case"))), "snake_case");
    }

    [Fact]
    public void UnderscoreAtAWordBoundaryIsEscaped()
    {
        AssertMarkdown(Doc(Paragraph(Text("_hello_"))), @"\_hello\_");
    }

    [Fact]
    public void LeadingHashIsEscaped()
    {
        AssertMarkdown(Doc(Paragraph(Text("# not a heading"))), @"\# not a heading");
    }

    [Theory]
    [InlineData("1. not a list", @"1\. not a list")]
    [InlineData("2024) not a list", @"2024\) not a list")]
    [InlineData("1.", @"1\.")]
    [InlineData("+ not a list", @"\+ not a list")]
    [InlineData("- not a list", @"\- not a list")]
    [InlineData("-", @"\-")]
    [InlineData("=", @"\=")]
    [InlineData("== ", @"\==")]
    [InlineData(@"a\n-:\nb", "a\n\\-:\nb")]
    [InlineData(@"a\n:-: \nb", "a\n\\:-: \nb")]
    [InlineData(@"a\n:\nb", "a\n:\nb")]
    [InlineData(@"a\n-\u000B\nb", "a\n\\-\u000B\nb")]
    [InlineData(@"a\u0000b", "a\uFFFDb")]
    [InlineData("> not a quote", @"\> not a quote")]
    [InlineData("    not code", "not code")]
    [InlineData(@"\tnot code", "not code")]
    [InlineData("   1. not a list", @"1\. not a list")]
    [InlineData("+1, 3.14, 1234567890. and = b", "+1, 3.14, 1234567890. and = b")]
    [InlineData("See 1. and + b", "See 1. and + b")]
    public void LineStartIsEscaped(string text, string expected)
    {
        AssertMarkdown(Doc(Paragraph(Text(text))), expected);
    }

    [Theory]
    [InlineData("1. item", @"1\. item")]
    [InlineData("# title", @"\# title")]
    [InlineData("+ item", @"\+ item")]
    [InlineData("===", @"\===")]
    [InlineData("---", @"\-\-\-")]
    [InlineData("    code", "code")]
    public void LineStartAfterAHardBreakIsEscaped(string text, string expected)
    {
        AssertMarkdown(Doc(Paragraph($$"""{{Text("first")}},{"type":"hardBreak"},{{Text(text)}}""")), "first  \n" + expected);
    }

    [Fact]
    public void LineStartAfterALineEndingOfTheTextIsEscaped()
    {
        AssertMarkdown(Doc(Paragraph(Text(@"a\r\n1. b\r+ c\n  # d"))), "a\n1\\. b\n\\+ c\n\\# d");
    }

    [Fact]
    public void LineStartSplitOverTwoNodesIsEscaped()
    {
        // The underline is dropped, so the text of the two nodes is written side by side
        AssertMarkdown(Doc(Paragraph($"""{Text("1")},{Text(". not a list", """{"type":"underline"}""")}""")), @"1\. not a list");
    }

    [Fact]
    public void LineStartInEmphasisIsNotEscaped()
    {
        AssertMarkdown(Doc(Paragraph(Text("1. bold", """{"type":"strong"}"""))), "**1. bold**");
    }

    [Fact]
    public void TextInTheMiddleOfALineIsNotEscapedAsALineStart()
    {
        AssertMarkdown(Doc(Paragraph($"""{Text("Issue ")},{Text("#1", """{"type":"strong"}""")},{Text(" - done")}""")), "Issue **#1** - done");
    }

    [Fact]
    public void LineStartOfAListItemIsEscaped()
    {
        AssertMarkdown(
            Doc($$"""{"type":"bulletList","content":[{"type":"listItem","content":[{{Paragraph(Text("1. not a nested list"))}}]}]}"""),
            @"- 1\. not a nested list");
    }

    [Theory]
    [InlineData("1. Introduction", "# 1. Introduction")]
    [InlineData("# not a closing sequence", "# # not a closing sequence")]
    [InlineData("#", @"# \#")]
    [InlineData("Issue ##", @"# Issue \##")]
    [InlineData("C#", "# C#")]
    public void HeadingTextIsEscaped(string text, string expected)
    {
        AssertMarkdown(Doc($$"""{"type":"heading","attrs":{"level":1},"content":[{{Text(text)}}]}"""), expected);
    }

    [Fact]
    public void SetextHeadingTextIsEscaped()
    {
        AssertMarkdown(
            Doc($$"""{"type":"heading","attrs":{"level":2},"content":[{{Text("1. Introduction")}}]}"""),
            "1\\. Introduction\n----------------",
            new AdfToMarkdownOptions { HeadingStyle = AdfHeadingStyle.Setext });
    }

    [Theory]
    [InlineData("&amp; &copy; &#169; &#xA9;", @"\&amp; \&copy; \&#169; \&#xA9;")]
    [InlineData("R&D, a & b, &copy and &;", "R&D, a & b, &copy and &;")]
    public void CharacterReferenceIsEscaped(string text, string expected)
    {
        AssertMarkdown(Doc(Paragraph(Text(text))), expected);
    }

    [Fact]
    public void CharacterReferenceSplitOverTwoNodesIsEscaped()
    {
        AssertMarkdown(Doc(Paragraph($"""{Text("&amp")},{Text(";", """{"type":"textColor","attrs":{"color":"#ff0000"}}""")}""")), @"\&amp;");
    }

    [Fact]
    public void LineEndingOfInlineCodeIsWrittenAsASpace()
    {
        AssertMarkdown(Doc(Paragraph(Text(@"a\n1. b", """{"type":"code"}"""))), "`a 1. b`");
    }

    [Theory]
    [InlineData("1. a")]
    [InlineData("2024) a")]
    [InlineData("+ a")]
    [InlineData("- a")]
    [InlineData("* a")]
    [InlineData("# a")]
    [InlineData("###### a")]
    [InlineData("#")]
    [InlineData("a #")]
    [InlineData("> a")]
    [InlineData("=")]
    [InlineData("===")]
    [InlineData("---")]
    [InlineData("- - -")]
    [InlineData("___")]
    [InlineData("    a")]
    [InlineData("\ta")]
    [InlineData("   1) a")]
    [InlineData("```")]
    [InlineData("~~~")]
    [InlineData("<div>")]
    [InlineData("[a]: b")]
    [InlineData("&amp; &copy; &#169; &#x41;")]
    [InlineData("a\n1. b\r\n# c\r+ d")]
    [InlineData("a\n\n    b")]
    [InlineData("a  \nb")]
    [InlineData("a\\")]
    public void MarkdownIsReadBackAsTheTextOfTheDocument(string text)
    {
        AdfNode[] Inlines(string value) => [new AdfText { Text = "x" }, new AdfHardBreak(), new AdfText { Text = value }];

        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = [new AdfText { Text = text }] },
                new AdfParagraph { Content = Inlines(text) },
                new AdfParagraph { Content = [new AdfText { Text = "1" }, new AdfText { Text = text, Marks = [new AdfUnderlineMark()] }] },
                new AdfHeading { Level = 1, Content = [new AdfText { Text = text }] },
                new AdfBulletList { Content = [new AdfListItem { Content = [new AdfParagraph { Content = Inlines(text) }] }] },
                new AdfOrderedList { Content = [new AdfListItem { Content = [new AdfParagraph { Content = [new AdfText { Text = text }] }] }] },
                new AdfBlockquote { Content = [new AdfParagraph { Content = Inlines(text) }] },
                new AdfParagraph { Content = [new AdfText { Text = text, Marks = [new AdfCodeMark()] }] },
            ],
        };

        var code = text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');

        // The heading is one line
        var heading = code;
        var expected = string.Join('\n', text, "x", text, "1" + text, heading, "x", text, text, "x", text, code);
        foreach (var options in new[] { new AdfToMarkdownOptions(), new AdfToMarkdownOptions { HeadingStyle = AdfHeadingStyle.Setext, LineBreakStyle = AdfLineBreakStyle.Backslash } })
        {
            var markdown = document.ToMarkdown(options);
            var tree = MarkdownSyntaxTree.ParseText(markdown);
            Assert.Equal(GetLines(expected), GetLines(MarkdownPlainTextRenderer.ToPlainText(tree)));

            // The text only adds paragraphs, with its empty lines: a code block would read as the same text
            var nodes = tree.GetRoot().DescendantNodes().ToList();
            Assert.DoesNotContain(nodes, node => node is MarkdownCodeBlockSyntax or MarkdownHtmlBlockSyntax or MarkdownThematicBreakSyntax or MarkdownRawHtmlSyntax);
            Assert.HasCount(1, nodes.OfType<MarkdownHeadingSyntax>());
            Assert.HasCount(2, nodes.OfType<MarkdownListItemSyntax>());
            Assert.HasCount(1, nodes.OfType<MarkdownBlockQuoteSyntax>());
        }

        // The parser removes the spaces and the tabs that start or end a line, and the empty lines
        static string[] GetLines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim(' ', '\t'))
            .Where(line => line.Length > 0)
            .ToArray();
    }

    // --- Headings ---

    [Theory]
    [InlineData(1, "# Title")]
    [InlineData(2, "## Title")]
    [InlineData(6, "###### Title")]
    public void Heading(int level, string expected)
    {
        AssertMarkdown(
            Doc($$"""{"type":"heading","attrs":{"level":{{level}}},"content":[{{Text("Title")}}]}"""),
            expected);
    }

    [Fact]
    public void SetextHeading()
    {
        AssertMarkdown(
            Doc($$"""{"type":"heading","attrs":{"level":1},"content":[{{Text("Title")}}]}"""),
            "Title\n=====",
            new AdfToMarkdownOptions { HeadingStyle = AdfHeadingStyle.Setext });
    }

    [Fact]
    public void SetextHeadingFallsBackToAtxBeyondLevelTwo()
    {
        AssertMarkdown(
            Doc($$"""{"type":"heading","attrs":{"level":3},"content":[{{Text("Title")}}]}"""),
            "### Title",
            new AdfToMarkdownOptions { HeadingStyle = AdfHeadingStyle.Setext });
    }

    // --- Blocks ---

    [Fact]
    public void Rule()
    {
        AssertMarkdown(Doc($$"""{{Paragraph(Text("a"))}},{"type":"rule"},{{Paragraph(Text("b"))}}"""), "a\n\n---\n\nb");
    }

    [Fact]
    public void Blockquote()
    {
        AssertMarkdown(
            Doc($$"""{"type":"blockquote","content":[{{Paragraph(Text("quoted"))}}]}"""),
            "> quoted");
    }

    [Fact]
    public void BlockquoteWithTwoParagraphs()
    {
        AssertMarkdown(
            Doc($$"""{"type":"blockquote","content":[{{Paragraph(Text("one"))}},{{Paragraph(Text("two"))}}]}"""),
            "> one\n>\n> two");
    }

    [Fact]
    public void CodeBlockWithLanguage()
    {
        AssertMarkdown(
            Doc($$"""{"type":"codeBlock","attrs":{"language":"csharp"},"content":[{{Text("var x = 1;")}}]}"""),
            "```csharp\nvar x = 1;\n```");
    }

    [Theory]
    [InlineData("c#")]
    [InlineData("objective-c")]
    [InlineData("c++")]
    [InlineData("f_sharp.1")]
    [InlineData("日本語")]
    public void CodeBlockWithLanguageThatIsAnIdentifier(string language)
    {
        var document = new AdfDocument { Content = [new AdfCodeBlock { Language = language, Content = [new AdfText { Text = "code" }] }] };
        Assert.Equal("```" + language + "\ncode\n```", document.ToMarkdown());
    }

    [Theory]
    [InlineData("js\n```\n<img src=x onerror=alert(1)>")]
    [InlineData("js\r<div>")]
    [InlineData("js `x`")]
    [InlineData("a b")]
    [InlineData("~~~")]
    [InlineData("<script>")]
    public void CodeBlockLanguageThatIsNotAnIdentifierIsDropped(string language)
    {
        var document = new AdfDocument { Content = [new AdfCodeBlock { Language = language, Content = [new AdfText { Text = "code" }] }] };
        foreach (var fence in new[] { '`', '~' })
        {
            var markdown = document.ToMarkdown(new AdfToMarkdownOptions { CodeBlockFenceCharacter = fence });
            var expectedFence = new string(fence, 3);
            Assert.Equal(expectedFence + "\ncode\n" + expectedFence, markdown);
            AssertNoRawHtml(markdown);
        }
    }

    [Fact]
    public void CodeBlockWithoutLanguage()
    {
        AssertMarkdown(
            Doc($$"""{"type":"codeBlock","content":[{{Text("plain")}}]}"""),
            "```\nplain\n```");
    }

    [Fact]
    public void CodeBlockContainingAFenceUsesALongerFence()
    {
        AssertMarkdown(
            Doc($$"""{"type":"codeBlock","content":[{{Text("a\\n```\\nb")}}]}"""),
            "````\na\n```\nb\n````");
    }

    [Fact]
    public void IndentedCodeBlock()
    {
        AssertMarkdown(
            Doc($$"""{"type":"codeBlock","content":[{{Text("line1\\nline2")}}]}"""),
            "    line1\n    line2",
            new AdfToMarkdownOptions { CodeBlockStyle = AdfCodeBlockStyle.Indented });
    }

    [Theory]
    [InlineData(AdfCodeBlockStyle.Fenced, '`')]
    [InlineData(AdfCodeBlockStyle.Fenced, '~')]
    [InlineData(AdfCodeBlockStyle.Indented, '`')]
    public void CodeBlockInAPipeTableCellIsWrittenAsCodeSpans(AdfCodeBlockStyle style, char fenceCharacter)
    {
        static AdfCodeBlock CodeBlock() => new() { Language = "html", Content = [new AdfText { Text = "<img src=x onerror=alert(1)>\n  if (a | b)\r\n\n`x`\n" }] };
        static AdfTableCell Cell(AdfNode content) => new() { Content = [content] };
        var row = new AdfTableRow
        {
            Content =
            [
                Cell(CodeBlock()),
                Cell(new AdfBulletList { Content = [new AdfListItem { Content = [CodeBlock()] }] }),
                Cell(new AdfParagraph { Content = [new AdfText { Text = "a" }, CodeBlock()] }),
            ],
        };
        var document = new AdfDocument { Content = [new AdfTable { Content = [row] }] };

        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { TableStyle = AdfTableStyle.PipeTable, CodeBlockStyle = style, CodeBlockFenceCharacter = fenceCharacter });
        const string Code = "`<img src=x onerror=alert(1)>`<br>`  if (a \\| b)`<br>`` `x` ``";
        Assert.Equal($"|  |  |  |\n| --- | --- | --- |\n| {Code} | - {Code} | a{Code} |", markdown);
        AssertRawHtml(markdown, "<br>", "<br>", "<br>", "<br>", "<br>", "<br>");

        var cells = MarkdownSyntaxTree.ParseText(markdown, MarkdownParseOptions.GitHubFlavored).GetRoot().DescendantNodes().OfType<MarkdownTableCellSyntax>().Skip(3).ToList();
        Assert.HasCount(3, cells);
        foreach (var cell in cells)
        {
            Assert.Equal(["<img src=x onerror=alert(1)>", "  if (a | b)", "`x`"], cell.DescendantNodes().OfType<MarkdownCodeSpanSyntax>().Select(codeSpan => codeSpan.Code).ToArray());
        }
    }

    [Theory]
    [InlineData(AdfCodeBlockStyle.Indented, '`')]
    [InlineData(AdfCodeBlockStyle.Fenced, '~')]
    public void CodeBlockInAParagraphIsWrittenAsCodeSpans(AdfCodeBlockStyle style, char fenceCharacter)
    {
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfText { Text = "a " }, new AdfCodeBlock { Content = [new AdfText { Text = "<img src=x onerror=alert(1)>\nb" }] }] }] };

        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { CodeBlockStyle = style, CodeBlockFenceCharacter = fenceCharacter });
        Assert.Equal("a `<img src=x onerror=alert(1)>`<br>`b`", markdown);
        AssertRawHtml(markdown, "<br>");
    }

    [Theory]
    [InlineData(AdfCodeBlockStyle.Fenced)]
    [InlineData(AdfCodeBlockStyle.Indented)]
    public void CodeBlockCarriageReturnIsALineEndingOfTheContainer(AdfCodeBlockStyle style)
    {
        static AdfCodeBlock CodeBlock() => new() { Content = [new AdfText { Text = "a\r<img src=x onerror=alert(1)>\r\nb" }] };
        var document = new AdfDocument
        {
            Content =
            [
                CodeBlock(),
                new AdfBlockquote { Content = [CodeBlock()] },
                new AdfBulletList { Content = [new AdfListItem { Content = [CodeBlock()] }] },
            ],
        };

        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { CodeBlockStyle = style });
        Assert.DoesNotContain('\r', markdown);
        AssertNoRawHtml(markdown);

        var codeBlocks = MarkdownSyntaxTree.ParseText(markdown).GetRoot().DescendantNodes().OfType<MarkdownCodeBlockSyntax>().ToList();
        Assert.HasCount(3, codeBlocks);
        foreach (var codeBlock in codeBlocks)
        {
            Assert.Equal("a\n<img src=x onerror=alert(1)>\nb", codeBlock.Code.TrimEnd('\n'));
        }
    }

    [Fact]
    public void HardBreak()
    {
        AssertMarkdown(
            Doc(Paragraph($$"""{{Text("line1")}},{"type":"hardBreak"},{{Text("line2")}}""")),
            "line1  \nline2");
    }

    [Fact]
    public void HardBreakWithBackslashStyle()
    {
        AssertMarkdown(
            Doc(Paragraph($$"""{{Text("line1")}},{"type":"hardBreak"},{{Text("line2")}}""")),
            "line1\\\nline2",
            new AdfToMarkdownOptions { LineBreakStyle = AdfLineBreakStyle.Backslash });
    }

    // --- Lists ---

    private static string ListItem(string content) => $$"""{"type":"listItem","content":[{{content}}]}""";

    [Fact]
    public void BulletList()
    {
        AssertMarkdown(
            Doc($$"""{"type":"bulletList","content":[{{ListItem(Paragraph(Text("one")))}},{{ListItem(Paragraph(Text("two")))}}]}"""),
            "- one\n- two");
    }

    [Fact]
    public void BulletListWithCustomMarker()
    {
        AssertMarkdown(
            Doc($$"""{"type":"bulletList","content":[{{ListItem(Paragraph(Text("one")))}}]}"""),
            "* one",
            new AdfToMarkdownOptions { UnorderedListMarker = '*' });
    }

    [Fact]
    public void OrderedList()
    {
        AssertMarkdown(
            Doc($$"""{"type":"orderedList","content":[{{ListItem(Paragraph(Text("one")))}},{{ListItem(Paragraph(Text("two")))}}]}"""),
            "1. one\n2. two");
    }

    [Fact]
    public void OrderedListWithStartNumber()
    {
        AssertMarkdown(
            Doc($$"""{"type":"orderedList","attrs":{"order":3},"content":[{{ListItem(Paragraph(Text("one")))}},{{ListItem(Paragraph(Text("two")))}}]}"""),
            "3. one\n4. two");
    }

    [Fact]
    public void OrderedListStartingAtZero()
    {
        AssertMarkdown(
            Doc($$"""{"type":"orderedList","attrs":{"order":0},"content":[{{ListItem(Paragraph(Text("one")))}}]}"""),
            "0. one");
    }

    [Fact]
    public void NestedBulletList()
    {
        var nested = $$"""{"type":"bulletList","content":[{{ListItem(Paragraph(Text("sub")))}}]}""";
        AssertMarkdown(
            Doc($$"""{"type":"bulletList","content":[{"type":"listItem","content":[{{Paragraph(Text("one"))}},{{nested}}]}]}"""),
            "- one\n\n  - sub");
    }

    [Fact]
    public void CodeBlockInsideAListItemIsIndented()
    {
        AssertMarkdown(
            Doc($$"""{"type":"bulletList","content":[{"type":"listItem","content":[{{Paragraph(Text("one"))}},{"type":"codeBlock","content":[{{Text("code")}}]}]}]}"""),
            "- one\n\n  ```\n  code\n  ```");
    }

    // --- Panels ---

    [Fact]
    public void InfoPanel()
    {
        AssertMarkdown(
            Doc($$"""{"type":"panel","attrs":{"panelType":"info"},"content":[{{Paragraph(Text("Careful"))}}]}"""),
            "> ℹ️ Careful");
    }

    [Fact]
    public void PanelAsGitHubAlert()
    {
        AssertMarkdown(
            Doc($$"""{"type":"panel","attrs":{"panelType":"warning"},"content":[{{Paragraph(Text("Careful"))}}]}"""),
            "> [!WARNING]\n> Careful",
            new AdfToMarkdownOptions { PanelStyle = AdfPanelStyle.GitHubAlert });
    }

    [Fact]
    public void PanelAsPlainBlockquote()
    {
        AssertMarkdown(
            Doc($$"""{"type":"panel","attrs":{"panelType":"info"},"content":[{{Paragraph(Text("Careful"))}}]}"""),
            "> Careful",
            new AdfToMarkdownOptions { PanelStyle = AdfPanelStyle.PlainText });
    }

    [Fact]
    public void PanelStartingWithAListKeepsTheMarkerOnItsOwnLine()
    {
        AssertMarkdown(
            Doc($$"""{"type":"panel","attrs":{"panelType":"info"},"content":[{"type":"bulletList","content":[{{ListItem(Paragraph(Text("one")))}}]}]}"""),
            "> ℹ️\n>\n> - one");
    }

    // --- Expand ---

    [Fact]
    public void Expand()
    {
        AssertMarkdown(
            Doc($$"""{"type":"expand","attrs":{"title":"More"},"content":[{{Paragraph(Text("Body"))}}]}"""),
            "> **More**\n>\n> Body");
    }

    [Fact]
    public void ExpandAsHtmlDetails()
    {
        AssertMarkdown(
            Doc($$"""{"type":"expand","attrs":{"title":"More"},"content":[{{Paragraph(Text("Body"))}}]}"""),
            "<details>\n<summary>More</summary>\n\nBody\n\n</details>",
            new AdfToMarkdownOptions { ExpandStyle = AdfExpandStyle.HtmlDetails });
    }

    [Fact]
    public void ExpandTitleIsHtmlEncodedInHtmlDetails()
    {
        var document = new AdfDocument
        {
            Content =
            [
                new AdfExpand { Title = "</summary><img src=x onerror=alert(1)>\n\n<script>alert(\"&\")</script>", Content = [new AdfParagraph { Content = [new AdfText { Text = "Body" }] }] },
                new AdfExpand { Title = "a\r\nb 😀 é", Content = [new AdfParagraph { Content = [new AdfText { Text = "Body" }] }] },
            ],
        };

        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { ExpandStyle = AdfExpandStyle.HtmlDetails });
        const string Summary = "<details>\n<summary>&lt;/summary&gt;&lt;img src=x onerror=alert(1)&gt;  &lt;script&gt;alert(&quot;&amp;&quot;)&lt;/script&gt;</summary>";
        const string Summary2 = "<details>\n<summary>a b 😀 é</summary>";
        Assert.Equal(Summary + "\n\nBody\n\n</details>\n\n" + Summary2 + "\n\nBody\n\n</details>", markdown);
        AssertRawHtml(markdown, Summary, "</details>", Summary2, "</details>");
    }

    [Fact]
    public void ExpandTitleInHtmlDetailsIsTextInAPipeTableCell()
    {
        // The cell is flattened into one line of Markdown: a backtick of the title would start a code span that ends in the
        // code span of the status, and leave its content outside
        var expand = new AdfNestedExpand { Title = "a` * _ [b] | \\ ~~c~~", Content = [new AdfParagraph { Content = [new AdfStatus { Text = "`<img src=x onerror=alert(1)>" }] }] };
        var document = new AdfDocument { Content = [new AdfTable { Content = [new AdfTableRow { Content = [new AdfTableCell { Content = [expand] }] }] }] };

        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { ExpandStyle = AdfExpandStyle.HtmlDetails });
        Assert.Equal("|  |\n| --- |\n| <details><br><summary>a&#96; &#42; &#95; &#91;b&#93; &#124; &#92; &#126;&#126;c&#126;&#126;</summary><br>`` `<img src=x onerror=alert(1)> ``<br></details> |", markdown);
        AssertRawHtml(markdown, "<details>", "<br>", "<summary>", "</summary>", "<br>", "<br>", "</details>");
    }

    [Theory]
    [InlineData(AdfExpandStyle.Blockquote, "> **a # b \\<img\\>**\n>\n> Body")]
    [InlineData(AdfExpandStyle.Heading, "### a # b \\<img\\>\n\nBody")]
    public void ExpandTitleLineEndingIsWrittenAsASpace(AdfExpandStyle style, string expected)
    {
        var document = new AdfDocument { Content = [new AdfExpand { Title = "a\n# b <img>", Content = [new AdfParagraph { Content = [new AdfText { Text = "Body" }] }] }] };
        Assert.Equal(expected, document.ToMarkdown(new AdfToMarkdownOptions { ExpandStyle = style }));
    }

    // --- Tasks and decisions ---

    [Fact]
    public void TaskList()
    {
        AssertMarkdown(
            Doc($$"""{"type":"taskList","attrs":{"localId":"l"},"content":[{"type":"taskItem","attrs":{"localId":"a","state":"TODO"},"content":[{{Text("todo")}}]},{"type":"taskItem","attrs":{"localId":"b","state":"DONE"},"content":[{{Text("done")}}]}]}"""),
            "- [ ] todo\n- [x] done");
    }

    [Fact]
    public void TaskListWithoutCheckboxes()
    {
        AssertMarkdown(
            Doc($$"""{"type":"taskList","attrs":{"localId":"l"},"content":[{"type":"taskItem","attrs":{"localId":"a","state":"DONE"},"content":[{{Text("done")}}]}]}"""),
            "- done",
            new AdfToMarkdownOptions { TaskListStyle = AdfTaskListStyle.PlainText });
    }

    [Fact]
    public void DecisionList()
    {
        AssertMarkdown(
            Doc($$"""{"type":"decisionList","attrs":{"localId":"l"},"content":[{"type":"decisionItem","attrs":{"localId":"a","state":"DECIDED"},"content":[{{Text("ship it")}}]}]}"""),
            "- ship it");
    }

    // --- Inline nodes ---

    [Fact]
    public void Mention()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"mention","attrs":{"id":"123","text":"@Alex"}}""")),
            "@Alex");
    }

    [Fact]
    public void MentionWithoutTextFallsBackToTheIdentifier()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"mention","attrs":{"id":"123"}}""")),
            "@123");
    }

    [Fact]
    public void MentionWithCustomFormat()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"mention","attrs":{"id":"123","text":"@Alex"}}""")),
            "Alex (123)",
            new AdfToMarkdownOptions { MentionFormat = "{text} ({id})" });
    }

    [Theory]
    [InlineData("@{text}", "{id}", "@{id}")]
    [InlineData("{text} ({id})", "{id}", "{id} (123)")]
    [InlineData("{id}: {text}, {id}", "{id}{text}", "123: {id}{text}, 123")]
    [InlineData("{other} {{text}}", "{text}", "{other} {{text}}")]
    public void PlaceholderInTheNameOfAMentionIsText(string format, string name, string expected)
    {
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfMention { Id = "123", Text = name }] }] };
        Assert.Equal(expected, document.ToMarkdown(new AdfToMarkdownOptions { MentionFormat = format }));
    }

    [Fact]
    public void MentionWithResolver()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"mention","attrs":{"id":"123"}}""")),
            "@Alex",
            new AdfToMarkdownOptions { MentionResolver = _ => "Alex" });
    }

    [Fact]
    public void Emoji()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"emoji","attrs":{"shortName":":grinning:","text":"😀"}}""")),
            "😀");
    }

    [Fact]
    public void EmojiAsShortName()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"emoji","attrs":{"shortName":":grinning:","text":"😀"}}""")),
            ":grinning:",
            new AdfToMarkdownOptions { EmojiRendering = AdfEmojiRendering.ShortName });
    }

    [Fact]
    public void EmojiWithoutTextFallsBackToTheShortName()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"emoji","attrs":{"shortName":":grinning:"}}""")),
            ":grinning:");
    }

    [Theory]
    [InlineData(AdfEmojiRendering.Text, "<img src=x onerror=alert(1)>", null, ":a:")]
    [InlineData(AdfEmojiRendering.Text, null, "<img src=x onerror=alert(1)>", ":a:")]
    [InlineData(AdfEmojiRendering.Text, null, null, "<img src=x onerror=alert(1)>")]
    [InlineData(AdfEmojiRendering.ShortName, "😀", null, "<img src=x onerror=alert(1)>")]
    [InlineData(AdfEmojiRendering.ShortName, "<img src=x onerror=alert(1)>", null, "")]
    public void EmojiIsEscaped(AdfEmojiRendering rendering, string? text, string? fallback, string shortName)
    {
        var emoji = new AdfEmoji { ShortName = shortName, Text = text, Fallback = fallback };
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [emoji] }] };
        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { EmojiRendering = rendering });
        Assert.Equal(@"\<img src=x onerror=alert(1)\>", markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void DateUsesMilliseconds()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"date","attrs":{"timestamp":"1704067200000"}}""")),
            "2024-01-01");
    }

    [Fact]
    public void DateOutOfRangeKeepsTheTimestamp()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"date","attrs":{"timestamp":"1767225667225600000"}}""")),
            "1767225667225600000");
    }

    [Fact]
    public void DateWithCustomFormat()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"date","attrs":{"timestamp":"1704067200000"}}""")),
            "01/01/2024",
            new AdfToMarkdownOptions { DateFormat = "dd/MM/yyyy" });
    }

    [Fact]
    public void Status()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"status","attrs":{"text":"In progress","color":"blue"}}""")),
            "`In progress`");
    }

    [Theory]
    [InlineData(@"a\n#1")]
    [InlineData(@"a\r\n#1")]
    [InlineData(@"a\r#1")]
    public void StatusLineEndingIsWrittenAsASpace(string text)
    {
        AssertMarkdown(
            Doc(Paragraph($$$"""{"type":"status","attrs":{"text":"{{{text}}}","color":"blue"}}""")),
            "`a #1`");
    }

    [Fact]
    public void StatusLineEndingIsWrittenAsASpaceWithCustomFormat()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"status","attrs":{"text":"a\n# b","color":"blue"}}""")),
            "**a # b**",
            new AdfToMarkdownOptions { StatusFormat = "**{text}**" });
    }

    [Fact]
    public void StatusWithCustomFormat()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"status","attrs":{"text":"In progress","color":"blue"}}""")),
            "**[In progress]**",
            new AdfToMarkdownOptions { StatusFormat = "**[{text}]**" });
    }

    [Theory]
    [InlineData("**{text}** ({color})", "{color}", "**{color}** (blue)")]
    [InlineData("{color}: {text}, {color}", "{text}{color}", "blue: {text}{color}, blue")]
    public void PlaceholderInTheTextOfAStatusIsText(string format, string text, string expected)
    {
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfStatus { Text = text, Color = "blue" }] }] };
        Assert.Equal(expected, document.ToMarkdown(new AdfToMarkdownOptions { StatusFormat = format }));
    }

    [Theory]
    [InlineData("a`<img src=x onerror=alert(1)>`b", "``a`<img src=x onerror=alert(1)>`b``")]
    [InlineData("`<img src=x onerror=alert(1)>", "`` `<img src=x onerror=alert(1)> ``")]
    [InlineData("a``b`<img>", "```a``b`<img>```")]
    public void StatusTextWithBackticksStaysInTheCodeSpan(string text, string expected)
    {
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfText { Text = "x " }, new AdfStatus { Text = text }, new AdfText { Text = " y" }] }] };
        var markdown = document.ToMarkdown();
        Assert.Equal("x " + expected + " y", markdown);
        AssertNoRawHtml(markdown);

        var tree = MarkdownSyntaxTree.ParseText(markdown);
        Assert.Equal("x " + text + " y", MarkdownPlainTextRenderer.ToPlainText(tree).Trim());
    }

    [Fact]
    public void StatusTextAndColorAreEscapedWithCustomFormat()
    {
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfStatus { Text = "`<img src=x onerror=alert(1)>`", Color = "<b>x</b>\n# y" }] }] };
        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { StatusFormat = "**{text}** ({color})" });
        Assert.Equal(@"**\`\<img src=x onerror=alert(1)\>\`** (\<b\>x\</b\> # y)", markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void EmptyStatusIsDropped()
    {
        var document = new AdfDocument
        {
            Content = [new AdfParagraph { Content = [new AdfText { Text = "x " }, new AdfStatus { Text = "" }, new AdfText { Text = " y " }, new AdfText { Text = "<img src=x onerror=alert(1)>`", Marks = [new AdfCodeMark()] }] }],
        };

        var markdown = document.ToMarkdown();
        Assert.Equal("x  y `` <img src=x onerror=alert(1)>` ``", markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void AdjacentCodeSpansAreSeparated()
    {
        // Joined, the backticks that end the first code span and start the second one would be a run that ends neither
        const string Code = "`<img src=x onerror=alert(1)>";
        static AdfNode Status(string text) => new AdfStatus { Text = text };
        static AdfNode CodeText(string text) => new AdfText { Text = text, Marks = [new AdfCodeMark()] };
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = [Status("a"), Status(Code)] },
                new AdfParagraph { Content = [CodeText("a"), Status(Code)] },
                new AdfParagraph { Content = [Status("a"), CodeText(Code)] },
                new AdfParagraph { Content = [Status("a"), new AdfCodeBlock { Content = [new AdfText { Text = Code }] }] },
                new AdfParagraph { Content = [Status(Code), Status("a")] },
            ],
        };

        var markdown = document.ToMarkdown();
        Assert.Equal(
            string.Join("\n\n", Enumerable.Repeat("`a` `` `<img src=x onerror=alert(1)> ``", 4)) + "\n\n`` `<img src=x onerror=alert(1)> `` `a`",
            markdown);
        AssertNoRawHtml(markdown);
        var codeSpans = MarkdownSyntaxTree.ParseText(markdown, MarkdownParseOptions.GitHubFlavored).GetRoot().DescendantNodes().OfType<MarkdownCodeSpanSyntax>().Select(span => span.Code);
        Assert.Equal(["a", Code, "a", Code, "a", Code, "a", Code, Code, "a"], codeSpans);
    }

    [Theory]
    [InlineData("`", "\\``b`", "`b")]
    [InlineData("a`", "a\\``b`", "a`b")]
    [InlineData("\\`", "\\\\\\``b`", "\\`b")]
    public void CodeSpanAfterAnEscapedBacktickIsNotSeparated(string text, string expected, string expectedText)
    {
        static AdfNode CodeText(string text) => new AdfText { Text = text, Marks = [new AdfCodeMark()] };
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = [new AdfText { Text = text }, CodeText("b")] },
                new AdfParagraph { Content = [new AdfText { Text = text }, new AdfStatus { Text = "b" }] },
            ],
        };

        var markdown = document.ToMarkdown();
        Assert.Equal(expected + "\n\n" + expected, markdown);

        var tree = MarkdownSyntaxTree.ParseText(markdown);
        Assert.Equal([expectedText, expectedText], MarkdownPlainTextRenderer.ToPlainText(tree).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Theory]
    [InlineData("a\\", "`a` ` a\\ `")]
    [InlineData("\\", "`a` ` \\ `")]
    public void CodeSpanEndingWithABackslashIsPadded(string code, string expected)
    {
        // The closing fence would follow a backslash as an escaped backtick does: the code span that follows would not
        // be separated from it
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfStatus { Text = "a" }, new AdfStatus { Text = code }, new AdfStatus { Text = "c" }] }] };
        var markdown = document.ToMarkdown();
        Assert.Equal(expected + " `c`", markdown);
        var codeSpans = MarkdownSyntaxTree.ParseText(markdown).GetRoot().DescendantNodes().OfType<MarkdownCodeSpanSyntax>().Select(span => span.Code);
        Assert.Equal(["a", code, "c"], codeSpans);
    }

    [Theory]
    [InlineData("see https://example.com/x", @"see https\://example.com/x")]
    [InlineData("HTTP://example.com/", @"HTTP\://example.com/")]
    [InlineData("1ftp://example.com/", @"1ftp\://example.com/")]
    [InlineData("www.example.com/", @"www\.example.com/")]
    [InlineData("(www.example.com/", @"(www\.example.com/")]
    [InlineData("mailto:a@example.com", @"mailto\:a@example.com")]
    [InlineData("tel:+123", @"tel\:+123")]
    [InlineData("https://example.com/<b>", @"https\://example.com/\<b\>")]
    [InlineData("whttps://example.com/", @"whttps\://example.com/")]
    [InlineData("wwwhttps://example.com/", @"wwwhttps\://example.com/")]
    [InlineData("xftp://example.com/", @"xftp\://example.com/")]
    [InlineData("httpx://example.com/", "httpx://example.com/")]
    [InlineData("https:/example.com/", "https:/example.com/")]
    [InlineData("http:", "http:")]
    [InlineData("http:/", "http:/")]
    [InlineData("http://", @"http\://")]
    [InlineData("awww.example.com/", "awww.example.com/")]
    [InlineData("hotel:+123", "hotel:+123")]
    public void ExtendedAutolinkInTextIsEscaped(string text, string expected)
    {
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfText { Text = text }, new AdfText { Text = "a <img src=x onerror=alert(1)>", Marks = [new AdfCodeMark()] }] }] };

        var markdown = document.ToMarkdown();
        Assert.Equal(expected + "`a <img src=x onerror=alert(1)>`", markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void ExtendedAutolinkSplitOverSeveralNodesIsEscaped()
    {
        AdfNode Code() => new AdfText { Text = "a <img src=x onerror=alert(1)>", Marks = [new AdfCodeMark()] };
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = [new AdfText { Text = "ht" }, new AdfEmoji { ShortName = ":x:", Text = "tps:" }, new AdfText { Text = "//example.com/" }, Code()] },
                new AdfParagraph { Content = [new AdfText { Text = "ww" }, new AdfText { Text = "w.example.com/", Marks = [new AdfUnderlineMark()] }, Code()] },
                new AdfParagraph { Content = [new AdfStatus { Text = "www" }, new AdfText { Text = ".example.com/" }, Code()] },
            ],
        };

        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { StatusFormat = "({text}" });
        Assert.Equal(
            "https\\://example.com/`a <img src=x onerror=alert(1)>`\n\n" +
            "www\\.example.com/`a <img src=x onerror=alert(1)>`\n\n" +
            "(www\\.example.com/`a <img src=x onerror=alert(1)>`",
            markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void ExtendedAutolinkInLinkTextIsNotEscaped()
    {
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = [new AdfText { Text = "https://example.com/ www.example.com", Marks = [new AdfLinkMark { Href = "https://example.com/" }] }] },
                new AdfParagraph { Content = [new AdfInlineCard { Url = "https://example.com/", Data = JsonDocument.Parse("""{"name":"https://example.com/"}""").RootElement }] },
            ],
        };

        var markdown = document.ToMarkdown();
        Assert.Equal("[https://example.com/ www.example.com](https://example.com/)\n\n[https://example.com/](https://example.com/)", markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void ExtendedAutolinkInALinkThatIsNotReadIsEscaped()
    {
        AdfNode Code() => new AdfText { Text = "a <img src=x onerror=alert(1)>", Marks = [new AdfCodeMark()] };
        var link = new AdfLinkMark { Href = "https://example.com/" };
        var mention = new AdfMention { Id = "https://example.com/", Text = "@b", Marks = [link] };
        var document = new AdfDocument
        {
            Content =
            [
                // A blank line ends the paragraph, and the link: there is one on each side
                new AdfParagraph { Content = [new AdfText { Text = "a\n\nb", Marks = [link] }, Code()] },

                // There are no links in links: the brackets around the mention are text
                new AdfParagraph { Content = [new AdfText { Text = "a ", Marks = [link] }, mention, new AdfText { Text = " https://example.com/x", Marks = [link] }, Code()] },

                // An identifier with spaces is not a destination
                new AdfParagraph { Content = [new AdfMention { Id = "https://example.com/x y", Text = "@a" }, Code()] },
            ],
        };

        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { MentionFormat = "[{text}]({id})" });
        Assert.Equal(
            "[a](https://example.com/)\n\n[b](https://example.com/)`a <img src=x onerror=alert(1)>`\n\n" +
            "[a [b](https://example.com/) https\\://example.com/x](https\\://example.com/)`a <img src=x onerror=alert(1)>`\n\n" +
            "[a](https\\://example.com/x y)`a <img src=x onerror=alert(1)>`",
            markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void PipesOfCodeSpansAreEscapedInAPipeTableCell()
    {
        AdfNode Cell(AdfNode inline) => new AdfTableCell { Content = [new AdfParagraph { Content = [inline] }] };
        var row = new AdfTableRow
        {
            Content =
            [
                Cell(new AdfStatus { Text = "a|<img src=x onerror=alert(1)>" }),
                Cell(new AdfText { Text = "b|<img src=x onerror=alert(1)>", Marks = [new AdfCodeMark()] }),
                Cell(new AdfText { Text = "c|d" }),
                Cell(new AdfText { Text = "e", Marks = [new AdfLinkMark { Href = "https://example.com/?a|b" }] }),
            ],
        };
        var document = new AdfDocument { Content = [new AdfTable { Content = [row] }] };

        var markdown = document.ToMarkdown();
        Assert.Equal(
            "|  |  |  |  |\n| --- | --- | --- | --- |\n| `a\\|<img src=x onerror=alert(1)>` | `b\\|<img src=x onerror=alert(1)>` | c\\|d | [e](https://example.com/?a\\|b) |",
            markdown);
        AssertNoRawHtml(markdown);

        var cells = MarkdownSyntaxTree.ParseText(markdown, MarkdownParseOptions.GitHubFlavored).GetRoot().DescendantNodes().OfType<MarkdownTableCellSyntax>().Skip(4).ToList();
        Assert.Equal(["a|<img src=x onerror=alert(1)>", "b|<img src=x onerror=alert(1)>", "c|d", "e"], cells.Select(cell => cell.GetPlainText()).ToArray());
        Assert.Equal("https://example.com/?a|b", cells[3].DescendantNodes().OfType<MarkdownLinkSyntax>().Single().Destination);
    }

    [Fact]
    public void PlaceholderIsDropped()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("a") + "," + PlaceholderJson)),
            "a");
    }

    [Fact]
    public void InlineCard()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"inlineCard","attrs":{"url":"https://example.com"}}""")),
            "<https://example.com>");
    }

    // --- Media ---

    private const string PlaceholderJson = """{"type":"placeholder","attrs":{"text":"type here"}}""";

    private const string ExternalMediaJson = """{"type":"media","attrs":{"type":"external","url":"https://example.com/a.png","alt":"A picture"}}""";

    private const string InlineMediaJson = """{"type":"mediaInline","attrs":{"type":"file","id":"abc","collection":"c","alt":"file.pdf"}}""";

    private const string StoredMediaJson = """{"type":"media","attrs":{"type":"file","id":"abc","collection":"c","alt":"A picture"}}""";

    private static string MediaSingle(string content)
        => """{"type":"mediaSingle","attrs":{"layout":"center"},"content":[""" + content + "]}";

    [Fact]
    public void ExternalMedia()
    {
        AssertMarkdown(
            Doc(MediaSingle(ExternalMediaJson)),
            "![A picture](https://example.com/a.png)");
    }

    [Fact]
    public void MediaWithCaption()
    {
        AssertMarkdown(
            Doc(MediaSingle(ExternalMediaJson + "," + """{"type":"caption","content":[""" + Text("The caption") + "]}")),
            "![A picture](https://example.com/a.png)\n\n*The caption*");
    }

    [Fact]
    public void StoredMediaWithoutResolverFallsBackToTheAlternativeText()
    {
        AssertMarkdown(
            Doc(MediaSingle(StoredMediaJson)),
            "A picture");
    }

    [Fact]
    public void StoredMediaWithResolver()
    {
        AssertMarkdown(
            Doc(MediaSingle(StoredMediaJson)),
            "![A picture](https://cdn.example.com/abc)",
            new AdfToMarkdownOptions { MediaUrlResolver = media => "https://cdn.example.com/" + media.Id });
    }

    [Fact]
    public void MediaCanBeSkipped()
    {
        AssertMarkdown(
            Doc(MediaSingle(ExternalMediaJson)),
            "",
            new AdfToMarkdownOptions { MediaRendering = AdfMediaRendering.Skip });
    }

    // --- Tables ---

    private static string Cell(string type, string text) => $$"""{"type":"{{type}}","content":[{{Paragraph(Text(text))}}]}""";

    private static string Row(params string[] cells) => $$"""{"type":"tableRow","content":[{{string.Join(",", cells)}}]}""";

    [Fact]
    public void TableWithHeaderRow()
    {
        AssertMarkdown(
            Doc($$"""{"type":"table","content":[{{Row(Cell("tableHeader", "a"), Cell("tableHeader", "b"))}},{{Row(Cell("tableCell", "c"), Cell("tableCell", "d"))}}]}"""),
            "| a | b |\n| --- | --- |\n| c | d |");
    }

    [Fact]
    public void TableWithoutHeaderRowGetsAnEmptyOne()
    {
        AssertMarkdown(
            Doc($$"""{"type":"table","content":[{{Row(Cell("tableCell", "a"), Cell("tableCell", "b"))}}]}"""),
            "|  |  |\n| --- | --- |\n| a | b |");
    }

    [Fact]
    public void TableCellWithBlockContentIsFlattened()
    {
        var cell = $$"""{"type":"tableCell","content":[{{Paragraph(Text("one"))}},{{Paragraph(Text("two"))}}]}""";
        AssertMarkdown(
            Doc($$"""{"type":"table","content":[{{Row(Cell("tableHeader", "h"))}},{{Row(cell)}}]}"""),
            "| h |\n| --- |\n| one<br>two |");
    }

    [Fact]
    public void TableWithSpansUsesHtmlWhenAutomatic()
    {
        var cell = $$"""{"type":"tableCell","attrs":{"colspan":2},"content":[{{Paragraph(Text("wide"))}}]}""";
        AssertMarkdown(
            Doc($$"""{"type":"table","content":[{{Row(cell)}}]}"""),
            "<table>\n<tr>\n<td colspan=\"2\">\n\nwide\n\n</td>\n</tr>\n</table>",
            new AdfToMarkdownOptions { TableStyle = AdfTableStyle.Auto });
    }

    [Theory]
    [InlineData(AdfTableStyle.PipeTable, "| h |\n| --- |\n| ab |")]
    [InlineData(AdfTableStyle.Html, "<table>\n<tr>\n<th>\n\nh\n\n</th>\n</tr>\n<tr>\n<td>\n\nab\n\n</td>\n</tr>\n</table>")]
    public void ParagraphInARowIsTheContentOfItsCell(AdfTableStyle style, string expected)
    {
        // The text nodes of the paragraph are one text, as in a cell: they are not converted as blocks
        AssertMarkdown(
            Doc($$"""{"type":"table","content":[{{Row(Cell("tableHeader", "h"))}},{{Row(Paragraph($"{Text("a")},{Text("b")}"))}}]}"""),
            expected,
            new AdfToMarkdownOptions { TableStyle = style });
    }

    [Fact]
    public void PipeCharacterInACellIsEscaped()
    {
        AssertMarkdown(
            Doc($$"""{"type":"table","content":[{{Row(Cell("tableHeader", "h"))}},{{Row(Cell("tableCell", "a|b"))}}]}"""),
            "| h |\n| --- |\n| a\\|b |");
    }

    // --- Layout ---

    [Fact]
    public void LayoutColumnsAreFlattened()
    {
        var column = $$"""{"type":"layoutColumn","attrs":{"width":50},"content":[{{Paragraph(Text("left"))}}]}""";
        var column2 = $$"""{"type":"layoutColumn","attrs":{"width":50},"content":[{{Paragraph(Text("right"))}}]}""";
        AssertMarkdown(
            Doc($$"""{"type":"layoutSection","content":[{{column}},{{column2}}]}"""),
            "left\n\nright");
    }

    // --- Unknown nodes ---

    [Fact]
    public void UnknownNodeIsSkipped()
    {
        AssertMarkdown(
            Doc($$"""{{Paragraph(Text("a"))}},{"type":"somethingNew","content":[{{Paragraph(Text("inner"))}}]}"""),
            "a");
    }

    [Fact]
    public void UnknownNodeContentCanBeKept()
    {
        AssertMarkdown(
            Doc($$"""{{Paragraph(Text("a"))}},{"type":"somethingNew","content":[{{Paragraph(Text("inner"))}}]}"""),
            "a\n\ninner",
            new AdfToMarkdownOptions { UnknownNodeHandling = AdfUnknownNodeHandling.KeepContent });
    }

    // --- Cards, extensions and remaining containers ---

    [Fact]
    public void BlockCard()
    {
        AssertMarkdown(
            Doc("""{"type":"blockCard","attrs":{"url":"https://example.com"}}"""),
            "<https://example.com>");
    }

    [Fact]
    public void BlockCardWithJsonLdDataUsesTheName()
    {
        AssertMarkdown(
            Doc("""{"type":"blockCard","attrs":{"data":{"name":"My page","url":"https://example.com/p"}}}"""),
            "[My page](https://example.com/p)");
    }

    [Fact]
    public void EmbedCard()
    {
        AssertMarkdown(
            Doc("""{"type":"embedCard","attrs":{"url":"https://example.com","layout":"wide"}}"""),
            "<https://example.com>");
    }

    [Theory]
    [InlineData("img src=x onerror=alert(1)", "[img src=x onerror=alert(1)](img%20src=x%20onerror=alert(1))")]
    [InlineData("https://example.com/><img src=x onerror=alert(1)>", @"[https://example.com/\>\<img src=x onerror=alert(1)\>](https://example.com/%3E%3Cimg%20src=x%20onerror=alert(1)%3E)")]
    [InlineData("https://example.com/`a", @"[https://example.com/\`a](https://example.com/%60a)")]
    [InlineData("script>", @"[script\>](script%3E)")]
    [InlineData("a:b", "[a:b](a:b)")]
    [InlineData("mailto:a@example.com", "<mailto:a@example.com>")]
    [InlineData(@"https://example.com/a\b|c", @"<https://example.com/a\b|c>")]
    public void CardUrlThatIsNotAnAbsoluteUriIsALink(string url, string expected)
    {
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = [new AdfInlineCard { Url = url }] },
                new AdfBlockCard { Url = url },
                new AdfEmbedCard { Url = url },
            ],
        };

        var markdown = document.ToMarkdown();
        Assert.Equal(expected + "\n\n" + expected + "\n\n" + expected, markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void ExtensionFallsBackToItsText()
    {
        AssertMarkdown(
            Doc("""{"type":"extension","attrs":{"extensionKey":"drawio","extensionType":"com.example","text":"Diagram"}}"""),
            "Diagram");
    }

    [Fact]
    public void BodiedExtensionConvertsItsContent()
    {
        AssertMarkdown(
            Doc($$"""{"type":"bodiedExtension","attrs":{"extensionKey":"k","extensionType":"t"},"content":[{{Paragraph(Text("inside"))}}]}"""),
            "inside");
    }

    [Fact]
    public void InlineExtensionFallsBackToItsText()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"inlineExtension","attrs":{"extensionKey":"k","extensionType":"t","text":"macro"}}""")),
            "macro");
    }

    [Fact]
    public void NestedExpand()
    {
        var inner = $$"""{"type":"nestedExpand","attrs":{"title":"Inner"},"content":[{{Paragraph(Text("Body"))}}]}""";
        AssertMarkdown(
            Doc($$"""{"type":"expand","attrs":{"title":"Outer"},"content":[{{inner}}]}"""),
            "> **Outer**\n>\n> > **Inner**\n> >\n> > Body");
    }

    [Fact]
    public void ExpandAsHeading()
    {
        AssertMarkdown(
            Doc($$"""{"type":"expand","attrs":{"title":"More"},"content":[{{Paragraph(Text("Body"))}}]}"""),
            "### More\n\nBody",
            new AdfToMarkdownOptions { ExpandStyle = AdfExpandStyle.Heading });
    }

    [Fact]
    public void MediaGroup()
    {
        AssertMarkdown(
            Doc("""{"type":"mediaGroup","content":[{"type":"media","attrs":{"type":"external","url":"https://example.com/a.png","alt":"A"}},{"type":"media","attrs":{"type":"external","url":"https://example.com/b.png","alt":"B"}}]}"""),
            "![A](https://example.com/a.png)\n\n![B](https://example.com/b.png)");
    }

    [Fact]
    public void InlineMedia()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("Before ") + "," + InlineMediaJson + "," + Text(" after"))),
            "Before file.pdf after");
    }

    [Fact]
    public void MediaWrappedInALinkMark()
    {
        const string Media = """{"type":"media","attrs":{"type":"external","url":"https://example.com/a.png","alt":"A"},"marks":[{"type":"link","attrs":{"href":"https://example.com"}}]}""";
        AssertMarkdown(
            Doc(MediaSingle(Media)),
            "[![A](https://example.com/a.png)](https://example.com)");
    }

    [Fact]
    public void MediaAsALink()
    {
        AssertMarkdown(
            Doc(MediaSingle(ExternalMediaJson)),
            "[A picture](https://example.com/a.png)",
            new AdfToMarkdownOptions { MediaRendering = AdfMediaRendering.Link });
    }

    [Theory]
    [InlineData(true, AdfMediaType.External, AdfMediaRendering.Link, "a*b", @"[a\*b](https://example.com/mark ""title"")")]
    [InlineData(false, AdfMediaType.External, AdfMediaRendering.Link, "a*b", @"[a\*b](https://example.com/mark ""title"")")]
    [InlineData(true, AdfMediaType.Link, AdfMediaRendering.Image, "a*b", @"[a\*b](https://example.com/mark ""title"")")]
    [InlineData(false, AdfMediaType.Link, AdfMediaRendering.Image, "a*b", @"[a\*b](https://example.com/mark ""title"")")]
    [InlineData(true, AdfMediaType.External, AdfMediaRendering.Link, null, @"[https://example.com/\[a\]](https://example.com/mark ""title"")")]
    [InlineData(true, AdfMediaType.External, AdfMediaRendering.Image, "a*b", @"[![a\*b](https://example.com/[a])](https://example.com/mark ""title"")")]
    public void MediaWrittenAsALinkUsesTheLinkOfItsMark(bool isMarkOnMedia, AdfMediaType type, AdfMediaRendering rendering, string? alt, string expected)
    {
        AdfMark[] marks = [new AdfLinkMark { Href = "https://example.com/mark", Title = "title" }];
        var media = new AdfMedia { Type = type, Url = "https://example.com/[a]", Alt = alt, Marks = isMarkOnMedia ? marks : [] };
        var mediaSingle = new AdfMediaSingle { Content = [media], Marks = isMarkOnMedia ? [] : marks };
        var markdown = new AdfDocument { Content = [mediaSingle] }.ToMarkdown(new AdfToMarkdownOptions { MediaRendering = rendering });
        Assert.Equal(expected, markdown);

        var links = MarkdownSyntaxTree.ParseText(markdown).GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Where(link => !link.IsImage);
        Assert.Equal("https://example.com/mark", Assert.Single(links).Destination);
    }

    [Theory]
    [InlineData("inlineCard", "a*b", @"[a\*b](https://example.com/mark)")]
    [InlineData("inlineCard", null, @"[https://example.com/\[a\]](https://example.com/mark)")]
    [InlineData("blockCard", "a*b", @"[a\*b](https://example.com/mark)")]
    [InlineData("mediaInline", "a*b", @"[a\*b](https://example.com/mark)")]
    [InlineData("mediaInline", null, @"[https://example.com/\[a\]](https://example.com/mark)")]
    [InlineData("media", "a*b", @"[a\*b](https://example.com/mark)")]
    [InlineData("paragraph", "a*b", @"[a\*b](https://example.com/mark)")]
    public void InlineNodeWrittenAsALinkUsesTheLinkOfItsMark(string type, string? name, string expected)
    {
        const string Url = "https://example.com/[a]";
        AdfMark[] marks = [new AdfLinkMark { Href = "https://example.com/mark" }];
        JsonElement? data = name is null ? null : JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["name"] = name });
        AdfNode node = type switch
        {
            "inlineCard" => new AdfInlineCard { Url = Url, Data = data, Marks = marks },
            "blockCard" => new AdfBlockCard { Url = Url, Data = data, Marks = marks },
            "mediaInline" => new AdfMediaInline { Type = AdfMediaType.File, Id = "1", Alt = name, Marks = marks },
            "media" => new AdfMedia { Type = AdfMediaType.External, Url = Url, Alt = name, Marks = marks },
            _ => new AdfParagraph { Content = [new AdfText { Text = name!, Marks = [new AdfLinkMark { Href = Url }] }], Marks = marks },
        };

        var markdown = new AdfDocument { Content = [new AdfParagraph { Content = [node] }] }.ToMarkdown(new AdfToMarkdownOptions { MediaRendering = AdfMediaRendering.Link, MediaUrlResolver = _ => Url });
        Assert.Equal(expected, markdown);
    }

    [Fact]
    public void InlineImageInALinkMarkIsKept()
    {
        AdfMark[] marks = [new AdfLinkMark { Href = "https://example.com/mark" }];
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = [new AdfMediaInline { Type = AdfMediaType.Image, Id = "1", Alt = "a", Marks = marks }] },
                new AdfParagraph { Content = [new AdfMedia { Type = AdfMediaType.File, Id = "1", Alt = "a", Marks = marks }] },
            ],
        };

        const string Expected = "[![a](https://example.com/a.png)](https://example.com/mark)";
        Assert.Equal(Expected + "\n\n" + Expected, document.ToMarkdown(new AdfToMarkdownOptions { MediaUrlResolver = _ => "https://example.com/a.png" }));
    }

    [Fact]
    public void LinkMarkWithASchemeThatIsNotAllowedKeepsTheLinkOfTheNode()
    {
        AdfMark[] marks = [new AdfLinkMark { Href = "javascript:alert(1)" }];
        static AdfMedia Media(params AdfMark[] marks) => new() { Type = AdfMediaType.External, Url = "https://example.com/a", Alt = "a", Marks = marks };
        var document = new AdfDocument
        {
            Content =
            [
                new AdfMediaSingle { Content = [Media(marks)] },
                new AdfMediaSingle { Content = [Media()], Marks = marks },
                new AdfParagraph { Content = [new AdfMediaInline { Type = AdfMediaType.Link, Id = "1", Alt = "a", Marks = marks }] },
                new AdfParagraph { Content = [new AdfInlineCard { Url = "https://example.com/a", Marks = marks }] },
            ],
        };

        var options = new AdfToMarkdownOptions { MediaRendering = AdfMediaRendering.Link, AllowedUrlSchemes = ["https"], MediaUrlResolver = _ => "https://example.com/a" };
        const string Expected = "[a](https://example.com/a)";
        Assert.Equal(Expected + "\n\n" + Expected + "\n\n" + Expected + "\n\n<https://example.com/a>", document.ToMarkdown(options));
    }

    [Fact]
    public void MediaAsAlternativeTextOnly()
    {
        AssertMarkdown(
            Doc(MediaSingle(ExternalMediaJson)),
            "A picture",
            new AdfToMarkdownOptions { MediaRendering = AdfMediaRendering.AltText });
    }

    // --- Remaining options ---

    [Fact]
    public void PanelAsHtml()
    {
        AssertMarkdown(
            Doc($$"""{"type":"panel","attrs":{"panelType":"note"},"content":[{{Paragraph(Text("content"))}}]}"""),
            "<div data-panel-type=\"note\">\n\ncontent\n\n</div>",
            new AdfToMarkdownOptions { PanelStyle = AdfPanelStyle.Html });
    }

    [Fact]
    public void DecisionListAsPlainText()
    {
        AssertMarkdown(
            Doc($$"""{"type":"decisionList","attrs":{"localId":"l"},"content":[{"type":"decisionItem","attrs":{"localId":"a","state":"DECIDED"},"content":[{{Text("one")}}]},{"type":"decisionItem","attrs":{"localId":"b","state":"DECIDED"},"content":[{{Text("two")}}]}]}"""),
            "one\n\ntwo",
            new AdfToMarkdownOptions { DecisionListStyle = AdfDecisionListStyle.PlainText });
    }

    [Fact]
    public void TableAsHtml()
    {
        AssertMarkdown(
            Doc($$"""{"type":"table","content":[{{Row(Cell("tableHeader", "h"))}},{{Row(Cell("tableCell", "c"))}}]}"""),
            "<table>\n<tr>\n<th>\n\nh\n\n</th>\n</tr>\n<tr>\n<td>\n\nc\n\n</td>\n</tr>\n</table>",
            new AdfToMarkdownOptions { TableStyle = AdfTableStyle.Html });
    }

    [Fact]
    public void TableStaysAPipeTableWhenAutomaticAndSimple()
    {
        AssertMarkdown(
            Doc($$"""{"type":"table","content":[{{Row(Cell("tableHeader", "a"))}},{{Row(Cell("tableCell", "b"))}}]}"""),
            "| a |\n| --- |\n| b |",
            new AdfToMarkdownOptions { TableStyle = AdfTableStyle.Auto });
    }

    [Fact]
    public void CustomThematicBreakAndCodeFence()
    {
        AssertMarkdown(
            Doc($$"""{"type":"rule"},{"type":"codeBlock","content":[{{Text("x")}}]}"""),
            "***\n\n~~~\nx\n~~~",
            new AdfToMarkdownOptions { ThematicBreak = "***", CodeBlockFenceCharacter = '~' });
    }

    // --- Cases found by running the converter over the third-party corpora ---

    [Fact]
    public void CodeBlockContentEndingWithANewlineDoesNotEmitABlankLine()
    {
        AssertMarkdown(
            Doc($$"""{"type":"codeBlock","attrs":{"language":"python"},"content":[{{Text("print('hello')\\n")}}]}"""),
            "```python\nprint('hello')\n```");
    }

    [Fact]
    public void BackslashInALinkTitleIsEscaped()
    {
        AssertMarkdown(
            Doc(Paragraph(Text("x", """{"type":"link","attrs":{"href":"https://example.com","title":"a \\\\ b"}}"""))),
            """[x](https://example.com "a \\\\ b")""");
    }

    [Fact]
    public void EmojiFallbackAttributeIsUsedWhenTextIsMissing()
    {
        AssertMarkdown(
            Doc(Paragraph("""{"type":"emoji","attrs":{"shortName":":smile:","fallback":"😄"}}""")),
            "😄");
    }

    [Fact]
    public void EmojiWithOnlyAFallbackAndNoShortName()
    {
        AssertMarkdown(Doc(Paragraph("""{"type":"emoji","attrs":{"fallback":"😊"}}""")), "😊");
    }

    [Fact]
    public void TaskItemWrappingItsContentInAParagraph()
    {
        AssertMarkdown(
            Doc($$"""{"type":"taskList","attrs":{"localId":"l"},"content":[{"type":"taskItem","attrs":{"localId":"a","state":"TODO"},"content":[{{Paragraph(Text("todo"))}}]}]}"""),
            "- [ ] todo");
    }

    [Fact]
    public void DecisionItemWithSeveralParagraphs()
    {
        AssertMarkdown(
            Doc($$"""{"type":"decisionList","attrs":{"localId":"l"},"content":[{"type":"decisionItem","attrs":{"localId":"a","state":"DECIDED"},"content":[{{Paragraph(Text("First"))}},{{Paragraph(Text("Second"))}}]}]}"""),
            "- First\n\n  Second");
    }

    [Fact]
    public void UnknownNodeCanThrow()
    {
        var json = Doc("""{"type":"somethingNew"}""");
        var options = new AdfToMarkdownOptions { UnknownNodeHandling = AdfUnknownNodeHandling.Throw };
        Assert.Throws<AdfException>(() => AdfToMarkdown.Convert(json, options));
    }

    [Theory]
    [InlineData("tableRow")]
    [InlineData("tableCell")]
    [InlineData("tableHeader")]
    [InlineData("taskItem")]
    [InlineData("decisionItem")]
    public void NodeOutsideItsParentKeepsItsContent(string type)
    {
        // These nodes are neither blocks nor inline nodes outside their table or list
        AssertMarkdown(Doc($$"""{"type":"{{type}}","content":[{{Paragraph(Text("content"))}}]}"""), "content");
        var inParagraph = $$"""{"type":"{{type}}","content":[{{Text("inline")}}]}""";
        AssertMarkdown(Doc(Paragraph(inParagraph)), "inline");
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void EscapeMatchesTheCharacterByCharacterEscaping()
    {
        // The characters that are escaped, those that decide whether they are, and others
        const string Alphabet = "\\*`[]<>|&\r\n_~-#;aZ09 \t.+=()!é😀";
        var random = new Random(42);
        var chars = new char[32];
        for (var i = 0; i < 100_000; i++)
        {
            var length = random.Next(chars.Length + 1);
            for (var j = 0; j < length; j++)
            {
                chars[j] = Alphabet[random.Next(Alphabet.Length)];
            }

            var text = new string(chars, 0, length);
            Assert.Equal(ReferenceEscape(text), MarkdownHelper.Escape(text));
        }

        // The escaping as it was written before it copied the characters that need no escaping at once
        static string ReferenceEscape(string text)
        {
            var sb = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                switch (c)
                {
                    case '\\' or '*' or '`' or '[' or ']' or '<' or '>' or '|' or '~':
                        sb.Append('\\').Append(c);
                        break;

                    case '&':
                        var length = i + 1 < text.Length && text[i + 1] is '#' ? 1 : 0;
                        while (i + 1 + length < text.Length && char.IsAsciiLetterOrDigit(text[i + 1 + length]))
                        {
                            length++;
                        }

                        if (length > 0 && i + 1 + length < text.Length && text[i + 1 + length] is ';')
                        {
                            sb.Append('\\');
                        }

                        sb.Append(c);
                        break;

                    case '\r':
                        if (i + 1 >= text.Length || text[i + 1] is not '\n')
                        {
                            sb.Append('\n');
                        }

                        break;

                    case '_':
                        if (i == 0 || !char.IsLetterOrDigit(text[i - 1]) || i + 1 >= text.Length || !char.IsLetterOrDigit(text[i + 1]))
                        {
                            sb.Append('\\');
                        }

                        sb.Append(c);
                        break;

                    case '-':
                        if ((i + 1 < text.Length && text[i + 1] == c) || (i > 0 && text[i - 1] == c))
                        {
                            sb.Append('\\');
                        }

                        sb.Append(c);
                        break;

                    default:
                        sb.Append(c);
                        break;
                }
            }

            return sb.ToString();
        }
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("a", "a")]
    [InlineData(" a ", "a")]
    [InlineData("\u00A0a", "a")]
    [InlineData("a\nb", "a<br>b")]
    [InlineData("a\n\n \n b \n", "a<br>b")]
    [InlineData("\n", "")]
    public void FlattenJoinsTheTrimmedLines(string content, string expected)
    {
        Assert.Equal(expected, MarkdownHelper.Flatten(content));
    }

    [Theory]
    [InlineData("", "1. ")]
    [InlineData("a", "1. a")]
    [InlineData("a\nb", "1. a\n   b")]
    [InlineData("a\n\nb", "1. a\n>\n   b")]
    [InlineData("a\n", "1. a\n>")]
    [InlineData("\n\n", "1. \n>\n>")]
    public void PrefixLinesPrefixesEveryLine(string content, string expected)
    {
        Assert.Equal(expected, MarkdownHelper.PrefixLines(content, "1. ", "   ", ">"));
    }

    [Fact]
    public void TextNodesWithTheSameMarksAreWrittenAsOneRun()
    {
        var strong = """{"type":"strong"}""";
        AssertMarkdown(Doc(Paragraph($"{Text("a", strong)},{Text("~", strong)},{Text("~ b  ", strong)}")), "**a\\~\\~ b**");
        AssertMarkdown(Doc(Paragraph($"""{Text("a ")},{Text("b", strong)},{Text(" c", strong)},{Text(" d \\t ")}""")), "a **b c** d");
        var emoji = $$"""{"type":"emoji","attrs":{"shortName":":x:","text":"x"},"marks":[{{strong}}]}""";
        AssertMarkdown(Doc(Paragraph($"{Text("a", strong)},{emoji},{Text("b ", strong)}")), "**axb**");
    }

    // --- Marks read back ---

    /// <summary>
    /// Returns the text and the marks of the HTML of an inline content: <c>{strong}a{}b</c> is a strong "a" and a "b"
    /// without marks. The marks are sorted, and the consecutive characters with the same marks are one run.
    /// </summary>
    private static string ReadMarks(string html)
    {
        var result = new StringBuilder();
        var open = new List<string>();
        var current = "";
        foreach (Match match in Regex.Matches(html, "<(?<close>/?)(?<name>[a-z0-9]+)(?: href=\"(?<href>[^\"]*)\")?[^>]*>|(?<text>[^<]+)", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(10)))
        {
            if (match.Groups["text"].Success)
            {
                var marks = string.Join(',', open.Order(StringComparer.Ordinal));
                if (marks != current)
                {
                    result.Append('{').Append(marks).Append('}');
                    current = marks;
                }

                result.Append(WebUtility.HtmlDecode(match.Groups["text"].Value));
            }
            else if (match.Groups["close"].Length > 0)
            {
                open.RemoveAt(open.Count - 1);
            }
            else if (match.Groups["name"].Value is "br" or "img")
            {
                result.Append('<').Append(match.Groups["name"].Value).Append('>');
            }
            else
            {
                open.Add(match.Groups["href"].Success ? "link=" + match.Groups["href"].Value : match.Groups["name"].Value);
            }
        }

        return result.ToString();
    }

    private static string ToHtml(string markdown, MarkdownParseOptions? parseOptions = null)
        => MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText(markdown, parseOptions ?? MarkdownParseOptions.GitHubFlavored)).TrimEnd('\n');

    private static AdfText MarkedText(string text, string marks) => new()
    {
        Text = text,
        Marks =
        [
            .. marks.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(AdfMark (mark) => mark switch
            {
                "strong" => new AdfStrongMark(),
                "em" => new AdfEmphasisMark(),
                "del" => new AdfStrikeMark(),
                "code" => new AdfCodeMark(),
                "sub" => new AdfSubSupMark { Type = AdfSubSupType.Subscript },
                "sup" => new AdfSubSupMark { Type = AdfSubSupType.Superscript },
                _ => new AdfLinkMark { Href = mark["link=".Length..] },
            }),
        ],
    };

    /// <summary>Asserts that the texts and their marks, in turn, read back from a paragraph and from a cell of a pipe table.</summary>
    private static void AssertMarksAreReadBack(params string[] runs)
    {
        AdfNode[] nodes = [.. runs.Chunk(2).Select(run => MarkedText(run[0], run[1]))];
        var expected = new StringBuilder();
        var previousMarks = "";
        foreach (var run in runs.Chunk(2))
        {
            var marks = string.Join(',', run[1].Split(',', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
            if (marks != previousMarks)
            {
                expected.Append('{').Append(marks).Append('}');
                previousMarks = marks;
            }

            expected.Append(run[0]);
        }

        var hasStrike = runs.Any(run => run.Contains("del", StringComparison.Ordinal));
        foreach (var marker in Enum.GetValues<AdfEmphasisMarker>())
        {
            var options = new AdfToMarkdownOptions { EmphasisMarker = marker };
            var paragraph = new AdfDocument { Content = [new AdfParagraph { Content = nodes }] }.ToMarkdown(options);
            foreach (var parseOptions in new[] { MarkdownParseOptions.Default, MarkdownParseOptions.GitHubFlavored })
            {
                // The strikethrough is an extension of GitHub Flavored Markdown
                if (hasStrike && parseOptions == MarkdownParseOptions.Default)
                    continue;

                Assert.Equal($"{expected}", ReadMarks(ToHtml(paragraph, parseOptions)["<p>".Length..^"</p>".Length]));
            }

            var table = new AdfDocument { Content = [new AdfTable { Content = [new AdfTableRow { Content = [new AdfTableHeader { Content = [new AdfParagraph { Content = nodes }] }] }] }] }.ToMarkdown(options);
            var tableHtml = ToHtml(table);
            var cell = tableHtml[(tableHtml.IndexOf("<th>", StringComparison.Ordinal) + "<th>".Length)..tableHtml.IndexOf("</th>", StringComparison.Ordinal)];
            Assert.Equal($"{expected}", ReadMarks(cell));
        }
    }

    [Theory]
    [InlineData("Name:", "strong", "value", "")]
    [InlineData("Status", "", ":", "strong", " ok", "")]
    [InlineData("a", "", "(b)", "strong", "c", "")]
    [InlineData("a", "", "(b)", "del", "c", "")]
    [InlineData("\"quoted\"", "em", "s", "")]
    [InlineData("x", "", "2", "strong,sup")]
    [InlineData("a", "strong", "b", "strong,code")]
    [InlineData("a", "strong", "b", "strong,del")]
    [InlineData("a", "", "b", "em", "c", "")]
    [InlineData("a", "", "b", "strong", "c", "")]
    [InlineData("a", "strong", "b", "em")]
    [InlineData("a", "em", "b", "em,strong", "c", "em")]
    [InlineData("a", "em", "b", "em,strong", "c", "strong")]
    [InlineData("a", "strong", "b", "em,strong", "c", "")]
    [InlineData("a", "del", "b", "strong", "c", "del")]
    [InlineData("a", "strong", "b", "strong,link=https://example.com/", "c", "strong")]
    [InlineData("a", "link=https://example.com/", "b", "link=https://example.com/,strong", "c", "")]
    [InlineData("a", "link=https://example.com/a", "b", "link=https://example.com/b")]
    [InlineData("*", "strong", "a", "em")]
    [InlineData("~", "del", "a", "")]
    [InlineData("€5", "strong", "x", "")]
    [InlineData("日本（語）", "strong", "です", "")]
    [InlineData("a", "", "`", "code,em", "b", "")]
    [InlineData("a", "sub", "b", "sup", "c", "sub,em")]
    public void MarksAreReadBack(params string[] runs)
    {
        AssertMarksAreReadBack(runs);
    }

    [Theory]
    [InlineData("a ", "strong", "b", "", "**a** b")]
    [InlineData("a", "strong", "b", "strong,code", "**a`b`**")]
    [InlineData("a", "", "b", "em", "a*b*")]
    [InlineData("Name:", "strong", "value", "", "<strong>Name:</strong>value")]
    public void MarksAreWrittenWithHtmlOnlyWhenTheDelimitersAreNotRead(string text1, string marks1, string text2, string marks2, string expected)
    {
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [MarkedText(text1, marks1), MarkedText(text2, marks2)] }] };
        Assert.Equal(expected, document.ToMarkdown());
    }

    [Fact]
    public void UnderscoreInAWordIsWrittenAsAnAsterisk()
    {
        var document = new AdfDocument { Content = [new AdfParagraph { Content = [MarkedText("a", ""), MarkedText("b", "em"), MarkedText("c ", ""), MarkedText("d", "em")] }] };
        Assert.Equal("a*b*c _d_", document.ToMarkdown(new AdfToMarkdownOptions { EmphasisMarker = AdfEmphasisMarker.Underscore }));
    }

    [Theory]
    [InlineData(AdfLineBreakStyle.TrailingSpaces)]
    [InlineData(AdfLineBreakStyle.Backslash)]
    public void HardBreaksInAMarkAreReadBack(AdfLineBreakStyle style)
    {
        var strong = new AdfStrongMark();
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = [new AdfText { Text = "a", Marks = [strong] }, new AdfHardBreak(), new AdfText { Text = "b", Marks = [strong] }] },
                new AdfParagraph { Content = [new AdfText { Text = "a", Marks = [strong] }, new AdfHardBreak(), new AdfHardBreak(), new AdfText { Text = "b", Marks = [strong] }, new AdfHardBreak()] },
            ],
        };

        var html = ToHtml(document.ToMarkdown(new AdfToMarkdownOptions { LineBreakStyle = style }));
        Assert.StartsWith("<p><strong>a", html);
        Assert.DoesNotContain("*", html);
        Assert.DoesNotContain("\\", html);
    }

    [Theory]
    [InlineData("a", "\nb")]
    [InlineData("a", "\n\nb")]
    [InlineData("a", " \n \n b")]
    [InlineData("a\n", "\nb")]
    [InlineData("a\n", "b")]
    public void BackslashHardBreakBeforeABlankLineIsNotReadAsText(string before, string after)
    {
        foreach (var breaks in new[] { 1, 2 })
        {
            var document = new AdfDocument { Content = [new AdfParagraph { Content = [new AdfText { Text = before }, .. Enumerable.Range(0, breaks).Select(_ => new AdfHardBreak()), new AdfText { Text = after }] }] };
            var html = ToHtml(document.ToMarkdown(new AdfToMarkdownOptions { LineBreakStyle = AdfLineBreakStyle.Backslash }));
            Assert.DoesNotContain("\\", html);
        }
    }

    // --- Escaping in GitHub Flavored Markdown ---

    [Fact]
    public void ExclamationMarkBeforeALinkIsEscaped()
    {
        var link = """{"type":"link","attrs":{"href":"https://e.com/"}}""";
        AssertMarkdown(Doc(Paragraph($"{Text("Look!")},{Text("here", link)}")), @"Look\![here](https://e.com/)");
        AssertMarkdown(Doc(Paragraph($"{Text(@"Look\\!")},{Text("here", link)}")), @"Look\\\![here](https://e.com/)");
        AssertMarkdown(Doc(Paragraph($$"""{{Text("Look!")}},{"type":"inlineCard","attrs":{"data":{"name":"n","url":"https://e.com/"} } }""")), @"Look\![n](https://e.com/)");
        AssertMarkdown(Doc(Paragraph(Text("Look!"))), "Look!");
        AssertMarksAreReadBack("Look!", "", "here", "link=https://e.com/");
        AssertMarksAreReadBack("Look!", "strong", "here", "strong,link=https://e.com/");
    }

    [Fact]
    public void SingleTildesAreEscaped()
    {
        AssertMarkdown(Doc(Paragraph(Text("use ~a~ here"))), @"use \~a\~ here");
        AssertMarksAreReadBack("use ~a~ here", "");
    }

    [Theory]
    [InlineData(AdfLineBreakStyle.TrailingSpaces)]
    [InlineData(AdfLineBreakStyle.Backslash)]
    public void HardBreakInATableCellIsReadBack(AdfLineBreakStyle style)
    {
        var cell = $$"""{"type":"tableHeader","content":[{{Paragraph($$"""{{Text("a")}},{"type":"hardBreak"},{{Text("b")}}""")}}]}""";
        var markdown = AdfToMarkdown.Convert(Doc($$"""{"type":"table","content":[{{Row(cell)}}]}"""), new AdfToMarkdownOptions { LineBreakStyle = style });
        Assert.Equal("| a<br>b |\n| --- |", markdown);
        Assert.Contains("<th>a<br>b</th>", ToHtml(markdown));
    }

    [Theory]
    [InlineData(@"a\|b", @"`a\\|b`")]
    [InlineData(@"a\\|b", @"`a\\\|b`")]
    [InlineData("a|b", @"`a\|b`")]
    public void BackslashBeforeAPipeInTheCodeOfATableCellIsReadBack(string code, string expected)
    {
        var document = new AdfDocument { Content = [new AdfTable { Content = [new AdfTableRow { Content = [new AdfTableHeader { Content = [new AdfParagraph { Content = [MarkedText(code, "code")] }] }] }] }] };
        Assert.Equal($"| {expected} |\n| --- |", document.ToMarkdown());
        AssertMarksAreReadBack(code, "code");
    }

    [Theory]
    [InlineData("https://example.com/?a&copy;=b")]
    [InlineData("https://example.com/a|b")]
    [InlineData(@"https://example.com/a\|b")]
    [InlineData("java&#115;cript:alert(1)")]
    [InlineData("javascript&colon;alert(1)")]
    public void LinkHrefIsReadBack(string href)
    {
        AdfNode[] inlines = [new AdfText { Text = "a", Marks = [new AdfLinkMark { Href = href }] }, new AdfText { Text = " " }, new AdfInlineCard { Url = href }];
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = inlines },
                new AdfTable { Content = [new AdfTableRow { Content = [new AdfTableHeader { Content = [new AdfParagraph { Content = inlines }] }] }] },
            ],
        };

        var destinations = MarkdownSyntaxTree.ParseText(document.ToMarkdown(), MarkdownParseOptions.GitHubFlavored).GetRoot().DescendantNodes()
            .Select(node => node switch
            {
                MarkdownLinkSyntax link => link.Destination,
                MarkdownAutolinkSyntax autolink => autolink.Destination,
                _ => null,
            })
            .OfType<string>()
            .Select(destination => destination.Replace("%5C", "\\", StringComparison.Ordinal));
        Assert.Equal([href, href, href, href], destinations);
    }

    // --- Blocks read back ---

    private static AdfParagraph TextParagraph(string text) => new() { Content = [new AdfText { Text = text }] };

    private static AdfListItem Item(string text) => new() { Content = [TextParagraph(text)] };

    private static AdfCodeBlock Code(string code) => new() { Content = [new AdfText { Text = code }] };

    private static void AssertHtml(string expected, AdfNode[] content, AdfToMarkdownOptions? options = null)
    {
        var markdown = new AdfDocument { Content = content }.ToMarkdown(options ?? new AdfToMarkdownOptions());
        Assert.Equal(expected, ToHtml(markdown));
    }

    [Theory]
    [InlineData(AdfHeadingStyle.Atx)]
    [InlineData(AdfHeadingStyle.Setext)]
    public void HardBreakInAHeadingIsReadBack(AdfHeadingStyle style)
    {
        AssertHtml(
            "<h2>a<br>b</h2>",
            [new AdfHeading { Level = 2, Content = [new AdfText { Text = "a" }, new AdfHardBreak(), new AdfText { Text = "b" }] }],
            new AdfToMarkdownOptions { HeadingStyle = style });
    }

    [Fact]
    public void ConsecutiveListsAreReadBackAsSeveralLists()
    {
        AssertHtml(
            "<ol>\n<li>a</li>\n<li>b</li>\n</ol>\n<ol start=\"5\">\n<li>c</li>\n</ol>\n<ol>\n<li>d</li>\n</ol>",
            [
                new AdfOrderedList { Content = [Item("a"), Item("b")] },
                new AdfOrderedList { Order = 5, Content = [Item("c")] },
                new AdfOrderedList { Content = [Item("d")] },
            ]);

        foreach (var marker in new[] { '-', '*', '+' })
        {
            AssertHtml(
                "<ul>\n<li>a</li>\n</ul>\n<ul>\n<li>b</li>\n</ul>\n<ul>\n<li>c</li>\n</ul>",
                [
                    new AdfBulletList { Content = [Item("a")] },
                    new AdfBulletList { Content = [Item("b")] },
                    new AdfBulletList { Content = [Item("c")] },
                ],
                new AdfToMarkdownOptions { UnorderedListMarker = marker });
        }
    }

    [Fact]
    public void ConsecutiveListsOfDifferentKindsAreReadBackAsSeveralLists()
    {
        AssertHtml(
            "<ul>\n<li>a</li>\n</ul>\n<ul>\n<li><input checked=\"\" disabled=\"\" type=\"checkbox\"> b</li>\n</ul>\n<ul>\n<li>c</li>\n</ul>",
            [
                new AdfBulletList { Content = [Item("a")] },
                new AdfTaskList { Content = [new AdfTaskItem { State = AdfTaskState.Done, Content = [new AdfText { Text = "b" }] }] },
                new AdfDecisionList { Content = [new AdfDecisionItem { Content = [new AdfText { Text = "c" }] }] },
            ]);
    }

    [Fact]
    public void ConsecutiveListsInALayoutAreReadBackAsSeveralLists()
    {
        static AdfLayoutColumn Column(string text) => new() { Content = [new AdfParagraph(), new AdfBulletList { Content = [Item(text)] }] };
        AssertHtml(
            "<ul>\n<li>a</li>\n</ul>\n<ul>\n<li>b</li>\n</ul>",
            [new AdfLayoutSection { Content = [Column("a"), Column("b")] }]);
    }

    [Fact]
    public void PanelWithAnEmptyFirstParagraphKeepsItsList()
    {
        AssertHtml(
            "<blockquote>\n<p>ℹ️</p>\n<ul>\n<li>a</li>\n<li>b</li>\n</ul>\n</blockquote>",
            [new AdfPanel { PanelType = AdfPanelType.Info, Content = [new AdfParagraph(), new AdfBulletList { Content = [Item("a"), Item("b")] }] }]);
    }

    [Fact]
    public void IndentedCodeBlockAfterAListOrAnotherCodeBlockIsReadBack()
    {
        AssertHtml(
            "<pre><code>1\n</code></pre>\n<pre><code>2\n</code></pre>\n<pre><code>3\n</code></pre>\n<ul>\n<li>a</li>\n</ul>\n<pre><code>4\n</code></pre>",
            [Code("1"), Code("2"), Code("3"), new AdfBulletList { Content = [Item("a")] }, Code("4")],
            new AdfToMarkdownOptions { CodeBlockStyle = AdfCodeBlockStyle.Indented });
    }

    [Fact]
    public void HardBreaksAtTheStartOfABlockAreDropped()
    {
        AdfNode[] content = [new AdfHardBreak(), new AdfHardBreak(), new AdfText { Text = "a" }];
        AssertHtml(
            "<ul>\n<li>a</li>\n</ul>\n<p>a</p>",
            [new AdfBulletList { Content = [new AdfListItem { Content = [new AdfParagraph { Content = content }] }] }, new AdfParagraph { Content = content }]);
    }

    [Theory]
    [InlineData(1234567890, "999999999")]
    [InlineData(int.MaxValue, "999999999")]
    [InlineData(999999998, "999999998")]
    [InlineData(-1, "0")]
    public void ListNumbersHaveAtMostNineDigits(int order, string expected)
    {
        AssertHtml(
            $"<ol start=\"{expected}\">\n<li>a</li>\n<li>b</li>\n<li>c</li>\n</ol>",
            [new AdfOrderedList { Order = order, Content = [Item("a"), Item("b"), Item("c")] }]);
    }

    // --- Schema types ---

    [Fact]
    public void BlockTaskItemIsACheckBox()
    {
        var item = (string state, string content) => $$"""{"type":"blockTaskItem","attrs":{"localId":"2","state":"{{state}}"},"content":[{{content}}]}""";
        AssertMarkdown(
            Doc($$"""{"type":"taskList","attrs":{"localId":"1"},"content":[{{item("TODO", Paragraph(Text("do it")))}},{{item("DONE", $"{Paragraph(Text("a"))},{Paragraph(Text("b"))}")}}]}"""),
            "- [ ] do it\n- [x] a\n\n  b");
    }

    [Fact]
    public void BlockTaskItemWithSeveralBlocksIsReadBack()
    {
        AssertHtml(
            "<ul>\n<li>\n<p><input disabled=\"\" type=\"checkbox\"> a</p>\n<p>b</p>\n<pre><code>c\n</code></pre>\n</li>\n</ul>",
            [new AdfTaskList { Content = [new AdfBlockTaskItem { State = AdfTaskState.ToDo, Content = [TextParagraph("a"), TextParagraph("b"), Code("c")] }] }]);
    }

    [Fact]
    public void SyncBlocksAreConverted()
    {
        AssertMarkdown(
            Doc($$"""{"type":"bodiedSyncBlock","attrs":{"resourceId":"r"},"content":[{{Paragraph(Text("a"))}}]},{"type":"syncBlock","attrs":{"resourceId":"r"} },{{Paragraph(Text("b"))}}"""),
            "a\n\nb");
    }

    [Fact]
    public void Documentation_SkippedNodes()
    {
        #region AdfToMarkdown_SkippedNodes
        var json = """
            {
              "version": 1,
              "type": "doc",
              "content": [
                { "type": "paragraph", "content": [ { "type": "text", "text": "Before" } ] },
                { "type": "somethingNew", "content": [ { "type": "paragraph", "content": [ { "type": "text", "text": "Inside" } ] } ] }
              ]
            }
            """;

        var skippedNodes = new List<AdfNode>();
        var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions { SkippedNodeCallback = skippedNodes.Add });

        Assert.Equal("Before", markdown);
        Assert.Equal("somethingNew", ((AdfUnknownNode)skippedNodes[0]).TypeName);
        #endregion

        Assert.Single(skippedNodes);
    }

    [Fact]
    public void SkippedNodeCallbackIsCalledForEachDroppedNode()
    {
        var json = Doc($$"""{"type":"syncBlock"},{{Paragraph($$"""{{Text("a")}},{"type":"newInline"}""")}},{"type":"newBlock"}""");

        var skipped = new List<AdfNode>();
        AssertMarkdown(json, "a", new AdfToMarkdownOptions { SkippedNodeCallback = skipped.Add });
        Assert.Equal(["SyncBlock", "newInline", "newBlock"], skipped.Select(node => node is AdfUnknownNode unknown ? unknown.TypeName : node.Kind.ToString()));

        // The content is kept: only the reference to the synchronized block is lost
        skipped.Clear();
        AssertMarkdown(json, "a", new AdfToMarkdownOptions { UnknownNodeHandling = AdfUnknownNodeHandling.KeepContent, SkippedNodeCallback = skipped.Add });
        Assert.IsType<AdfSyncBlock>(Assert.Single(skipped));
    }

    // --- URL schemes ---

    [Fact]
    public void Documentation_AllowedUrlSchemes()
    {
        #region AdfToMarkdown_AllowedUrlSchemes
        var json = """
            {
              "version": 1,
              "type": "doc",
              "content": [
                {
                  "type": "paragraph",
                  "content": [
                    { "type": "text", "text": "safe", "marks": [ { "type": "link", "attrs": { "href": "https://example.com" } } ] },
                    { "type": "text", "text": " and " },
                    { "type": "text", "text": "unsafe", "marks": [ { "type": "link", "attrs": { "href": "javascript:alert(1)" } } ] }
                  ]
                }
              ]
            }
            """;

        var markdown = AdfToMarkdown.Convert(json, new AdfToMarkdownOptions { AllowedUrlSchemes = ["https", "http", "mailto"] });
        Assert.Equal("[safe](https://example.com) and unsafe", markdown);
        #endregion
    }

    [Theory]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("JavaScript:alert(1)", false)]
    [InlineData(" javascript:alert(1)", false)]
    [InlineData("java\nscript:alert(1)", false)]
    [InlineData("data:text/html,a", false)]
    [InlineData("http://example.com/", false)]
    [InlineData("https://example.com/", true)]
    [InlineData("HTTPS://example.com/", true)]
    [InlineData("/browse/ABC-1:2", true)]
    [InlineData("?a:b", true)]
    [InlineData("#a:b", true)]
    [InlineData("page", true)]
    public void OnlyTheAllowedSchemesAreLinks(string url, bool isAllowed)
    {
        AdfLinkMark link = new() { Href = url };
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = [new AdfText { Text = "a", Marks = [link] }, new AdfText { Text = " " }, new AdfInlineCard { Url = url }] },
                new AdfBlockCard { Url = url },
                new AdfEmbedCard { Url = url },
                new AdfMediaSingle { Content = [new AdfMedia { Type = AdfMediaType.External, Url = url, Alt = "b" }] },
                new AdfMediaSingle { Marks = [link], Content = [new AdfMedia { Type = AdfMediaType.File, Id = "1", Alt = "c" }] },
            ],
        };

        static int CountLinks(string markdown) => MarkdownSyntaxTree.ParseText(markdown, MarkdownParseOptions.GitHubFlavored).GetRoot().DescendantNodes().Count(node => node is MarkdownLinkSyntax or MarkdownAutolinkSyntax);
        var markdown = document.ToMarkdown(new AdfToMarkdownOptions { AllowedUrlSchemes = ["https"] });
        Assert.Equal(isAllowed ? 6 : 0, CountLinks(markdown));
        Assert.Equal(6, CountLinks(document.ToMarkdown()));

        var text = MarkdownPlainTextRenderer.ToPlainText(MarkdownSyntaxTree.ParseText(markdown));
        Assert.Contains("a", text);
        if (!isAllowed)
        {
            Assert.Contains("\nb\nc", text);
        }
    }

    // --- Media and dates ---

    [Fact]
    public void LinkOfAMediaSingleIsKeptWhenItsMediaHasAnotherMark()
    {
        const string Json = """{"type":"mediaSingle","content":[{"type":"media","attrs":{"type":"external","url":"https://example.com/a.png","alt":"A"},"marks":[{"type":"border","attrs":{"size":1,"color":"#000"}}]}],"marks":[{"type":"link","attrs":{"href":"https://example.com"}}]}""";
        AssertMarkdown(Doc(Json), "[![A](https://example.com/a.png)](https://example.com)");
    }

    [Theory]
    [InlineData("-9223372036854775808", "-9223372036854775808")]
    [InlineData("45792000000", "1971-06-15")]
    public void DateAtTheLimits(string timestamp, string expected)
    {
        AssertMarkdown(Doc(Paragraph($$"""{"type":"date","attrs":{"timestamp":"{{timestamp}}"} }""")), expected);
    }

    // --- Size of the tables ---

    [Fact]
    public void ShortRowsAreNotPadded()
    {
        AssertMarkdown(
            Doc($$"""{"type":"table","content":[{{Row(Cell("tableHeader", "a"), Cell("tableHeader", "b"))}},{{Row(Cell("tableCell", "c"))}},{{Row()}}]}"""),
            "| a | b |\n| --- | --- |\n| c |\n|  |");
        AssertHtml(
            "<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>c</td>\n<td></td>\n</tr>\n<tr>\n<td></td>\n<td></td>\n</tr>\n</tbody>\n</table>",
            [
                new AdfTable
                {
                    Content =
                    [
                        new AdfTableRow { Content = [new AdfTableHeader { Content = [TextParagraph("a")] }, new AdfTableHeader { Content = [TextParagraph("b")] }] },
                        new AdfTableRow { Content = [new AdfTableCell { Content = [TextParagraph("c")] }] },
                        new AdfTableRow(),
                    ],
                },
            ]);
    }

    [Fact]
    public void SizeOfATableIsProportionalToTheSizeOfItsJson()
    {
        const int Count = 4000;
        var document = new AdfDocument
        {
            Content =
            [
                new AdfTable
                {
                    Content =
                    [
                        new AdfTableRow { Content = [.. Enumerable.Range(0, Count).Select(_ => new AdfTableCell())] },
                        .. Enumerable.Range(0, Count).Select(_ => new AdfTableRow()),
                    ],
                },
            ],
        };

        Assert.InRange(document.ToMarkdown().Length, 1, document.ToJsonString().Length);
    }
}
