using System.Collections.Concurrent;
using System.Globalization;
using Meziantou.Framework.WebPlatform;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.HtmlToMarkdownTests;

public sealed class HtmlToMarkdownConverterTests
{
    private static void AssertHtmlToMarkdown(string html, string expectedMarkdown, HtmlToMarkdownOptions? options = null)
    {
        var actual = options is null
            ? HtmlToMarkdown.Convert(html)
            : HtmlToMarkdown.Convert(html, options);
        Assert.Equal(expectedMarkdown, actual);
    }

    [Fact]
    public void ReadmeExample_Convert()
    {
        #region HtmlToMarkdown_Convert
        var html = "<h1>Title</h1><p>Hello <strong>world</strong></p>";
        var markdown = HtmlToMarkdown.Convert(html);
        Assert.Equal("""
            # Title

            Hello **world**
            """, markdown);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Options()
    {
        #region HtmlToMarkdown_Options
        var html = "<h1>Title</h1><p>Line 1<br>Line 2</p>";

        var markdown = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions
        {
            HeadingStyle = HeadingStyle.Setext,
            EmphasisMarker = EmphasisMarker.Underscore,
            CodeBlockStyle = CodeBlockStyle.Fenced,
            CodeBlockFenceCharacter = '~',
            UnorderedListMarker = '*',
            ThematicBreak = "***",
            LineBreakStyle = LineBreakStyle.Backslash,
            UseSimplePunctuation = true,
            EmojiShortcodeMode = EmojiShortcodeMode.GitHub,
            UnknownElementHandling = UnknownElementHandling.StripKeepContent,
        });
        Assert.Equal("""
            Title
            =====

            Line 1\
            Line 2
            """, markdown);
        #endregion
    }

    [Fact]
    public void ReadmeExample_SimplePunctuation()
    {
        #region HtmlToMarkdown_SimplePunctuation
        var markdown = HtmlToMarkdown.Convert(
            "<p>“Hello” ‘Hello’ — – … « »</p>",
            new HtmlToMarkdownOptions { UseSimplePunctuation = true });
        Assert.Equal("""
            "Hello" 'Hello' \-\-\- \-\- ... &lt;&lt; &gt;&gt;
            """, markdown);
        #endregion
    }

    [Fact]
    public void ReadmeExample_EmojiShortcodes()
    {
        #region HtmlToMarkdown_EmojiShortcodes
        var markdown = HtmlToMarkdown.Convert("<p>I ❤️ Markdown</p>", new HtmlToMarkdownOptions
        {
            EmojiShortcodeMode = EmojiShortcodeMode.GitHub,
        });
        Assert.Equal("I :heart: Markdown", markdown);

        var unicodeMarkdown = HtmlToMarkdown.Convert("<p>I ❤️ Markdown</p>", new HtmlToMarkdownOptions
        {
            EmojiShortcodeMode = EmojiShortcodeMode.Unicode,
        });
        Assert.Equal("I :red_heart: Markdown", unicodeMarkdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_Blocks()
    {
        #region HtmlToMarkdown_Blocks
        var markdown = HtmlToMarkdown.Convert("""
            <h2>Release notes</h2>
            <p>This version adds two features.</p>
            <blockquote><p>Upgrade before the end of the year.</p></blockquote>
            <hr>
            <h3>Changes</h3>
            """);
        Assert.Equal("""
            ## Release notes

            This version adds two features.

            > Upgrade before the end of the year.

            ---

            ### Changes
            """, markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_Inlines()
    {
        #region HtmlToMarkdown_Inlines
        var markdown = HtmlToMarkdown.Convert("""
            <p>
              <strong>Bold</strong>, <em>italic</em>, <del>deleted</del> and <code>code</code>.
              Read <a href="https://example.com/docs" title="Documentation">the docs</a>.
              <img src="logo.png" alt="Logo">
            </p>
            """);
        Assert.Equal("""
            **Bold**, *italic*, ~~deleted~~ and `code`. Read [the docs](https://example.com/docs "Documentation"). ![Logo](logo.png)
            """, markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_LineBreaks()
    {
        #region HtmlToMarkdown_LineBreaks
        var html = "<p>Line 1<br>Line 2</p>";

        // Two trailing spaces by default
        var markdown = HtmlToMarkdown.Convert(html);
        Assert.Equal("Line 1  \nLine 2", markdown);

        var backslash = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { LineBreakStyle = LineBreakStyle.Backslash });
        Assert.Equal("Line 1\\\nLine 2", backslash);
        #endregion
    }

    [Fact]
    public void DocumentationExample_Escaping()
    {
        #region HtmlToMarkdown_Escaping
        var markdown = HtmlToMarkdown.Convert("""
            <p>1. Use *.txt files</p>
            <p># is not a heading, and [this] is not a link</p>
            <p>Neither is https://example.com, nor www.example.com</p>
            """);
        Assert.Equal("""
            1\. Use \*.txt files

            \# is not a heading, and \[this\] is not a link

            Neither is https\://example.com, nor www\.example.com
            """, markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_Lists()
    {
        #region HtmlToMarkdown_Lists
        var markdown = HtmlToMarkdown.Convert("""
            <ul>
              <li>Fruits
                <ol start="3">
                  <li>Apple</li>
                  <li>Banana</li>
                </ol>
              </li>
              <li><input type="checkbox" checked> Done</li>
              <li><input type="checkbox"> To do</li>
            </ul>
            """);
        Assert.Equal("""
            - Fruits

              3. Apple
              4. Banana
            - [x] Done
            - [ ] To do
            """, markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_CodeBlocks()
    {
        #region HtmlToMarkdown_CodeBlocks
        var html = """
            <pre><code class="language-csharp">var x = 1;
            Console.WriteLine(x);
            </code></pre>
            """;

        var fenced = HtmlToMarkdown.Convert(html);
        Assert.Equal("""
            ```csharp
            var x = 1;
            Console.WriteLine(x);
            ```
            """, fenced);

        var indented = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { CodeBlockStyle = CodeBlockStyle.Indented });
        Assert.Equal("""
                var x = 1;
                Console.WriteLine(x);
            """, indented);
        #endregion
    }

    [Fact]
    public void DocumentationExample_Tables()
    {
        #region HtmlToMarkdown_Tables
        var markdown = HtmlToMarkdown.Convert("""
            <table>
              <thead>
                <tr><th>Name</th><th style="text-align: right">Price</th><th align="center">Stock</th></tr>
              </thead>
              <tbody>
                <tr><td>Apple</td><td>$1.20</td><td>Yes</td></tr>
                <tr><td>Banana<br>(organic)</td><td>$0.80</td><td>No</td></tr>
              </tbody>
            </table>
            """);
        Assert.Equal("""
            | Name | Price | Stock |
            | --- | ---: | :---: |
            | Apple | $1.20 | Yes |
            | Banana<br>(organic) | $0.80 | No |
            """, markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_DefinitionLists()
    {
        #region HtmlToMarkdown_DefinitionLists
        var markdown = HtmlToMarkdown.Convert("""
            <dl>
              <dt>HTML</dt>
              <dd>The markup language of the web.</dd>
              <dt>CSS</dt>
              <dd>The style sheet language of the web.</dd>
            </dl>
            """);
        Assert.Equal("""
            HTML
            :   The markup language of the web.

            CSS
            :   The style sheet language of the web.
            """, markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_Containers()
    {
        #region HtmlToMarkdown_Containers
        var markdown = HtmlToMarkdown.Convert("""
            <article>
              <header><h1>Title</h1></header>
              <section><p>Some <span class="highlight">text</span>.</p></section>
              <script>alert('removed')</script>
            </article>
            """);
        Assert.Equal("""
            # Title

            Some text.
            """, markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_UnknownElements()
    {
        #region HtmlToMarkdown_UnknownElements
        var html = "<p>Water is H<sub>2</sub>O</p>";

        var passThrough = HtmlToMarkdown.Convert(html);
        Assert.Equal("Water is H<sub>2</sub>O", passThrough);

        var strip = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { UnknownElementHandling = UnknownElementHandling.Strip });
        Assert.Equal("Water is HO", strip);

        var keepContent = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { UnknownElementHandling = UnknownElementHandling.StripKeepContent });
        Assert.Equal("Water is H2O", keepContent);
        #endregion
    }

    [Fact]
    public void DocumentationExample_UntrustedHtml()
    {
        #region HtmlToMarkdown_UntrustedHtml
        var untrustedHtml = """<p>Hello <u onclick="steal()">world</u></p>""";

        // With the default options, the unknown element is copied with its attributes
        var unsafeMarkdown = HtmlToMarkdown.Convert(untrustedHtml);
        Assert.Equal("""Hello <u onclick="steal()">world</u>""", unsafeMarkdown);

        // Sanitize the HTML first: the event handlers, scripts and javascript: URLs are removed
        var sanitizedDocument = Document.ParseHtml(untrustedHtml);
        var markdown = HtmlToMarkdown.Convert(sanitizedDocument);
        Assert.Equal("Hello <u>world</u>", markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_CompleteDocument()
    {
        #region HtmlToMarkdown_CompleteDocument
        var html = """
            <!DOCTYPE html>
            <html>
            <head><title>Page title</title></head>
            <body><h1>Title</h1><p>Content</p></body>
            </html>
            """;

        // The content of the body is converted, and the head is ignored
        var document = HtmlDocumentParser.ParseDocument(html);
        var markdown = HtmlToMarkdown.Convert(document);
        Assert.Equal("""
            # Title

            Content
            """, markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_SetextHeadings()
    {
        #region HtmlToMarkdown_SetextHeadings
        var markdown = HtmlToMarkdown.Convert("<h1>Title</h1><h2>Section</h2><h3>Subsection</h3>", new HtmlToMarkdownOptions
        {
            HeadingStyle = HeadingStyle.Setext,
        });
        Assert.Equal("""
            Title
            =====

            Section
            -------

            ### Subsection
            """, markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_MarkdownStyle()
    {
        #region HtmlToMarkdown_MarkdownStyle
        var markdown = HtmlToMarkdown.Convert("<p><strong>Note</strong>: <em>read</em> this.</p><hr><ul><li>One</li><li>Two</li></ul>", new HtmlToMarkdownOptions
        {
            EmphasisMarker = EmphasisMarker.Underscore,
            ThematicBreak = "* * *",
            UnorderedListMarker = '+',
        });
        Assert.Equal("""
            __Note__: _read_ this.

            * * *

            + One
            + Two
            """, markdown);
        #endregion
    }

    [Fact]
    public void DocumentationExample_InvalidOptionValue()
    {
        #region HtmlToMarkdown_InvalidOptionValue
        var options = new HtmlToMarkdownOptions();
        Assert.Throws<ArgumentOutOfRangeException>("value", () => options.UnorderedListMarker = '#');
        Assert.Throws<ArgumentOutOfRangeException>("value", () => options.CodeBlockFenceCharacter = '"');
        #endregion
    }

    // --- Empty / trivial inputs ---

    [Fact]
    public void EmptyString()
    {
        AssertHtmlToMarkdown(
            "",
            "");
    }

    [Fact]
    public void WhitespaceOnly()
    {
        AssertHtmlToMarkdown(
            "   ",
            "");
    }

    [Fact]
    public void PlainText()
    {
        AssertHtmlToMarkdown(
            "plain text",
            "plain text");
    }

    [Fact]
    public void PlainText_MultipleWords()
    {
        AssertHtmlToMarkdown(
            "hello world",
            "hello world");
    }

    [Fact]
    public void PlainText_Emoji_Default()
    {
        AssertHtmlToMarkdown(
            "I ❤️ Markdown",
            "I ❤️ Markdown");
    }

    [Fact]
    public void PlainText_Emoji_GitHubShortcode()
    {
        AssertHtmlToMarkdown(
            "I ❤️ Markdown",
            "I :heart: Markdown",
            options: new() { EmojiShortcodeMode = EmojiShortcodeMode.GitHub });
    }

    [Fact]
    public void PlainText_Emoji_UnicodeShortcode()
    {
        AssertHtmlToMarkdown(
            "I ❤️ Markdown",
            "I :red_heart: Markdown",
            options: new() { EmojiShortcodeMode = EmojiShortcodeMode.Unicode });
    }

    [Fact]
    public void HtmlEntity_Emoji_GitHubShortcode()
    {
        AssertHtmlToMarkdown(
            "I &#x2764;&#xFE0F; Markdown",
            "I :heart: Markdown",
            options: new() { EmojiShortcodeMode = EmojiShortcodeMode.GitHub });
    }

    // --- Headings (ATX) ---

    [Fact]
    public void Heading_H1()
    {
        AssertHtmlToMarkdown(
            "<h1>Title</h1>",
            "# Title");
    }

    [Fact]
    public void Heading_H2()
    {
        AssertHtmlToMarkdown(
            "<h2>Subtitle</h2>",
            "## Subtitle");
    }

    [Fact]
    public void Heading_H3()
    {
        AssertHtmlToMarkdown(
            "<h3>H3</h3>",
            "### H3");
    }

    [Fact]
    public void Heading_H4()
    {
        AssertHtmlToMarkdown(
            "<h4>H4</h4>",
            "#### H4");
    }

    [Fact]
    public void Heading_H5()
    {
        AssertHtmlToMarkdown(
            "<h5>H5</h5>",
            "##### H5");
    }

    [Fact]
    public void Heading_H6()
    {
        AssertHtmlToMarkdown(
            "<h6>H6</h6>",
            "###### H6");
    }

    [Fact]
    public void Heading_Setext_H1()
    {
        AssertHtmlToMarkdown(
            "<h1>Title</h1>",
            """
            Title
            =====
            """,
            options: new() { HeadingStyle = HeadingStyle.Setext });
    }

    [Fact]
    public void Heading_Setext_H2()
    {
        AssertHtmlToMarkdown(
            "<h2>Subtitle</h2>",
            """
            Subtitle
            --------
            """,
            options: new() { HeadingStyle = HeadingStyle.Setext });
    }

    [Fact]
    public void Heading_Setext_FallsBackToAtxForH3()
    {
        AssertHtmlToMarkdown(
            "<h3>H3</h3>",
            "### H3",
            options: new() { HeadingStyle = HeadingStyle.Setext });
    }

    [Fact]
    public void Heading_Setext_FallsBackToAtxForH4()
    {
        AssertHtmlToMarkdown(
            "<h4>H4</h4>",
            "#### H4",
            options: new() { HeadingStyle = HeadingStyle.Setext });
    }

    [Fact]
    public void Heading_WithInlineFormatting()
    {
        AssertHtmlToMarkdown(
            "<h1><strong>Bold</strong> heading</h1>",
            "# **Bold** heading");
    }

    [Fact]
    public void Heading_WithBackticks()
    {
        AssertHtmlToMarkdown(
            "<h1>Sample `foo`</h1>",
            "# Sample \\`foo\\`");
    }

    [Fact]
    public void Heading_WithSpecialChars()
    {
        AssertHtmlToMarkdown(
            "<h1>Use *asterisks* and _underscores_</h1>",
            "# Use \\*asterisks\\* and \\_underscores\\_");
    }

    [Fact]
    public void Heading_WithBracketsAndParens()
    {
        AssertHtmlToMarkdown(
            "<h1>See [link](url) for details</h1>",
            "# See \\[link\\](url) for details");
    }

    [Fact]
    public void Heading_Empty()
    {
        AssertHtmlToMarkdown(
            "<h1></h1>",
            "");
    }

    // --- Paragraphs ---

    [Fact]
    public void Paragraph_Single()
    {
        AssertHtmlToMarkdown(
            "<p>Hello world</p>",
            "Hello world");
    }

    [Fact]
    public void Paragraph_Multiple()
    {
        AssertHtmlToMarkdown(
            """
            <p>First paragraph</p>
            <p>Second paragraph</p>
            """,
            """
            First paragraph

            Second paragraph
            """);
    }

    [Fact]
    public void Paragraph_WithLineBreak()
    {
        AssertHtmlToMarkdown(
            "<p>Line one<br>Line two</p>",
            "Line one  \nLine two");
    }

    [Fact]
    public void Paragraph_WithLineBreak_Backslash()
    {
        AssertHtmlToMarkdown(
            "<p>Line one<br>Line two</p>",
            "Line one\\\nLine two",
            options: new() { LineBreakStyle = LineBreakStyle.Backslash });
    }

    // --- Strong / Bold ---

    [Fact]
    public void Strong_Tag()
    {
        AssertHtmlToMarkdown(
            "<strong>bold</strong>",
            "**bold**");
    }

    [Fact]
    public void Strong_BTag()
    {
        AssertHtmlToMarkdown(
            "<b>bold</b>",
            "**bold**");
    }

    [Fact]
    public void Strong_Underscore_StrongTag()
    {
        AssertHtmlToMarkdown(
            "<strong>bold</strong>",
            "__bold__",
            options: new() { EmphasisMarker = EmphasisMarker.Underscore });
    }

    [Fact]
    public void Strong_Underscore_BTag()
    {
        AssertHtmlToMarkdown(
            "<b>bold</b>",
            "__bold__",
            options: new() { EmphasisMarker = EmphasisMarker.Underscore });
    }

    [Fact]
    public void Strong_Empty()
    {
        AssertHtmlToMarkdown(
            "<strong></strong>",
            "");
    }

    // --- Emphasis / Italic ---

    [Fact]
    public void Emphasis_EmTag()
    {
        AssertHtmlToMarkdown(
            "<em>italic</em>",
            "*italic*");
    }

    [Fact]
    public void Emphasis_ITag()
    {
        AssertHtmlToMarkdown(
            "<i>italic</i>",
            "*italic*");
    }

    [Fact]
    public void Emphasis_Underscore_EmTag()
    {
        AssertHtmlToMarkdown(
            "<em>italic</em>",
            "_italic_",
            options: new() { EmphasisMarker = EmphasisMarker.Underscore });
    }

    [Fact]
    public void Emphasis_Underscore_ITag()
    {
        AssertHtmlToMarkdown(
            "<i>italic</i>",
            "_italic_",
            options: new() { EmphasisMarker = EmphasisMarker.Underscore });
    }

    // --- Combined emphasis ---

    [Fact]
    public void CombinedEmphasis_StrongOutside()
    {
        AssertHtmlToMarkdown(
            "<strong><em>bold italic</em></strong>",
            "***bold italic***");
    }

    [Fact]
    public void CombinedEmphasis_EmOutside()
    {
        AssertHtmlToMarkdown(
            "<em><strong>bold italic</strong></em>",
            "***bold italic***");
    }

    // --- Strikethrough ---

    [Fact]
    public void Strikethrough_DelTag()
    {
        AssertHtmlToMarkdown(
            "<del>deleted</del>",
            "~~deleted~~");
    }

    [Fact]
    public void Strikethrough_STag()
    {
        AssertHtmlToMarkdown(
            "<s>strikethrough</s>",
            "~~strikethrough~~");
    }

    [Fact]
    public void Strikethrough_StrikeTag()
    {
        AssertHtmlToMarkdown(
            "<strike>strikethrough</strike>",
            "~~strikethrough~~");
    }

    // --- Inline code ---

    [Fact]
    public void InlineCode_Simple()
    {
        AssertHtmlToMarkdown(
            "<code>code</code>",
            "`code`");
    }

    [Fact]
    public void InlineCode_ContainingBacktick()
    {
        AssertHtmlToMarkdown(
            "<code>a `b` c</code>",
            "``a `b` c``");
    }

    [Fact]
    public void InlineCode_BackticksAtStartAndEnd()
    {
        AssertHtmlToMarkdown(
            "<code>`code`</code>",
            "`` `code` ``");
    }

    [Fact]
    public void InlineCode_TripleBackticksAtStartAndEnd()
    {
        AssertHtmlToMarkdown(
            "<code>```code```</code>",
            "```` ```code``` ````");
    }

    // --- Links ---

    [Fact]
    public void Link_Simple()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com">text</a>""",
            "[text](https://example.com)");
    }

    [Fact]
    public void Link_WithTitle()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com" title="Title">text</a>""",
            """[text](https://example.com "Title")""");
    }

    [Fact]
    public void Link_NoHref()
    {
        AssertHtmlToMarkdown(
            "<a>text</a>",
            "text");
    }

    [Fact]
    public void Link_EmptyHref()
    {
        AssertHtmlToMarkdown(
            """<a href="">text</a>""",
            "[text]()");
    }

    [Fact]
    public void Link_WithInlineFormatting()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com"><strong>bold link</strong></a>""",
            "[**bold link**](https://example.com)");
    }

    [Fact]
    public void Link_UrlWithParentheses()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com/path_(with_parens)">text</a>""",
            "[text](https://example.com/path_(with_parens))");
    }

    // --- Images ---

    [Fact]
    public void Image_WithAlt()
    {
        AssertHtmlToMarkdown(
            """<img src="image.png" alt="alt text">""",
            "![alt text](image.png)");
    }

    [Fact]
    public void Image_WithAltAndTitle()
    {
        AssertHtmlToMarkdown(
            """<img src="image.png" alt="alt" title="Title">""",
            """![alt](image.png "Title")""");
    }

    [Fact]
    public void Image_NoAlt()
    {
        AssertHtmlToMarkdown(
            """<img src="image.png">""",
            "![](image.png)");
    }

    // --- Horizontal rules ---

    [Fact]
    public void HorizontalRule_Hr()
    {
        AssertHtmlToMarkdown(
            "<hr>",
            "---");
    }

    [Fact]
    public void HorizontalRule_HrSelfClosing()
    {
        AssertHtmlToMarkdown(
            "<hr/>",
            "---");
    }

    [Fact]
    public void HorizontalRule_HrSelfClosingSpace()
    {
        AssertHtmlToMarkdown(
            "<hr />",
            "---");
    }

    [Fact]
    public void HorizontalRule_CustomStyle()
    {
        AssertHtmlToMarkdown(
            "<hr>",
            "***",
            options: new() { ThematicBreak = "***" });
    }

    // --- Unordered lists ---

    [Fact]
    public void UnorderedList_Simple()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>Item 1</li>
                <li>Item 2</li>
                <li>Item 3</li>
            </ul>
            """,
            """
            - Item 1
            - Item 2
            - Item 3
            """);
    }

    [Fact]
    public void UnorderedList_AsteriskMarker()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>Item 1</li>
                <li>Item 2</li>
            </ul>
            """,
            """
            * Item 1
            * Item 2
            """,
            options: new() { UnorderedListMarker = '*' });
    }

    [Fact]
    public void UnorderedList_PlusMarker()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>Item 1</li>
                <li>Item 2</li>
            </ul>
            """,
            """
            + Item 1
            + Item 2
            """,
            options: new() { UnorderedListMarker = '+' });
    }

    // --- Ordered lists ---

    [Fact]
    public void OrderedList_Simple()
    {
        AssertHtmlToMarkdown(
            """
            <ol>
                <li>First</li>
                <li>Second</li>
                <li>Third</li>
            </ol>
            """,
            """
            1. First
            2. Second
            3. Third
            """);
    }

    [Fact]
    public void OrderedList_WithStartAttribute()
    {
        AssertHtmlToMarkdown(
            """
            <ol start="5">
                <li>Fifth</li>
                <li>Sixth</li>
            </ol>
            """,
            """
            5. Fifth
            6. Sixth
            """);
    }

    // --- Nested lists ---

    [Fact]
    public void NestedList_UnorderedInUnordered()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>Item 1
                    <ul>
                        <li>Nested 1</li>
                        <li>Nested 2</li>
                    </ul>
                </li>
                <li>Item 2</li>
            </ul>
            """,
            """
            - Item 1
              - Nested 1
              - Nested 2
            - Item 2
            """);
    }

    [Fact]
    public void NestedList_OrderedInUnordered()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>Item 1
                    <ol>
                        <li>Nested 1</li>
                        <li>Nested 2</li>
                    </ol>
                </li>
                <li>Item 2</li>
            </ul>
            """,
            """
            - Item 1
              1. Nested 1
              2. Nested 2
            - Item 2
            """);
    }

    [Fact]
    public void NestedList_DeeplyNested()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>L1
                    <ul>
                        <li>L2
                            <ul>
                                <li>L3</li>
                            </ul>
                        </li>
                    </ul>
                </li>
            </ul>
            """,
            """
            - L1
              - L2
                - L3
            """);
    }

    [Theory]
    [InlineData("<ul>a</ul>", "- a")]
    [InlineData("<ul><li>a</li><li>b</li></ul>", "- a\n- b")]
    [InlineData("<li>a</li><ul><li>b</li></ul><li>c</li>", "- a\n- b\n- c")]
    [InlineData("a<ul><ol><li>b</li></ol>c</ul>d", "- a\n- b\n- c\n- d")]
    [InlineData("<ul><blockquote>a</blockquote></ul>", "- a")]
    [InlineData("<ul><dl><dt>a</dt></dl></ul>", "- a")]
    [InlineData("<ul><table><tr><td>a</td></tr></table></ul>", "- | a |\n  | --- |")]
    [InlineData("<ul></ul>", "")]
    public void NestedList_DirectlyInListAtMaximumDepth(string content, string expectedItems)
    {
        // The lists are nested in 64 levels at most: the items of the deeper lists are written in the last level
        const int MaximumDepth = 64;
        var html = string.Concat(Enumerable.Repeat("<ul>", MaximumDepth)) + content + string.Concat(Enumerable.Repeat("</ul>", MaximumDepth));

        var parentMarkers = string.Concat(Enumerable.Repeat("- ", MaximumDepth - 1));
        var expected = expectedItems is "" ? "" : parentMarkers + expectedItems.Replace("\n", "\n" + new string(' ', parentMarkers.Length), StringComparison.Ordinal);
        Assert.Equal(expected, HtmlToMarkdown.Convert(html));
    }

    // --- Loose lists (items containing paragraphs) ---

    [Fact]
    public void LooseList()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li><p>Item 1</p></li>
                <li><p>Item 2</p></li>
            </ul>
            """,
            """
            - Item 1

            - Item 2
            """);
    }

    // --- Task lists ---

    [Fact]
    public void TaskList_Unchecked()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li><input type="checkbox" disabled> Task 1</li>
            </ul>
            """,
            "- [ ] Task 1");
    }

    [Fact]
    public void TaskList_Checked()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li><input type="checkbox" checked disabled> Task 1</li>
            </ul>
            """,
            "- [x] Task 1");
    }

    [Fact]
    public void TaskList_Mixed()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li><input type="checkbox" disabled> Todo</li>
                <li><input type="checkbox" checked disabled> Done</li>
                <li>Regular item</li>
            </ul>
            """,
            """
            - [ ] Todo
            - [x] Done
            - Regular item
            """);
    }

    // --- Blockquotes ---

    [Fact]
    public void Blockquote_Simple()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <p>Quote</p>
            </blockquote>
            """,
            "> Quote");
    }

    [Fact]
    public void Blockquote_MultiParagraph()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <p>First</p>
                <p>Second</p>
            </blockquote>
            """,
            """
            > First
            >
            > Second
            """);
    }

    [Fact]
    public void Blockquote_Nested()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <blockquote>
                    <p>Nested</p>
                </blockquote>
            </blockquote>
            """,
            "> > Nested");
    }

    [Fact]
    public void Blockquote_WithList()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <ul>
                    <li>Item 1</li>
                    <li>Item 2</li>
                </ul>
            </blockquote>
            """,
            """
            > - Item 1
            > - Item 2
            """);
    }

    // --- Code blocks ---

    [Fact]
    public void CodeBlock_Fenced()
    {
        AssertHtmlToMarkdown(
            "<pre><code>var x = 1;\nvar y = 2;</code></pre>",
            """
            ```
            var x = 1;
            var y = 2;
            ```
            """);
    }

    [Fact]
    public void CodeBlock_FencedWithLanguage()
    {
        AssertHtmlToMarkdown(
            """<pre><code class="language-javascript">console.log('hello');</code></pre>""",
            """
            ```javascript
            console.log('hello');
            ```
            """);
    }

    [Fact]
    public void CodeBlock_FencedWithLanguageAndBackticksInContent()
    {
        AssertHtmlToMarkdown(
            """<pre><code class="language-javascript">const fence = "```";</code></pre>""",
            """
            ````javascript
            const fence = "```";
            ````
            """);
    }

    [Fact]
    public void CodeBlock_FencedWithBackticksInContent()
    {
        AssertHtmlToMarkdown(
            "<pre><code>use ``` for code</code></pre>",
            """
            ````
            use ``` for code
            ````
            """);
    }

    [Fact]
    public void CodeBlock_Indented()
    {
        AssertHtmlToMarkdown(
            "<pre><code>var x = 1;\nvar y = 2;</code></pre>",
            "    var x = 1;\n    var y = 2;",
            options: new() { CodeBlockStyle = CodeBlockStyle.Indented });
    }

    [Fact]
    public void CodeBlock_PreWithoutCode()
    {
        AssertHtmlToMarkdown(
            "<pre>preformatted text</pre>",
            """
            ```
            preformatted text
            ```
            """);
    }

    [Fact]
    public void CodeBlock_PreWithoutCode_WithBackticksInContent()
    {
        AssertHtmlToMarkdown(
            "<pre>use ``` for code</pre>",
            """
            ````
            use ``` for code
            ````
            """);
    }

    // --- Tables ---

    [Fact]
    public void Table_Simple()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>Header 1</th>
                        <th>Header 2</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>Cell 1</td>
                        <td>Cell 2</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Header 1 | Header 2 |
            | --- | --- |
            | Cell 1 | Cell 2 |
            """);
    }

    [Fact]
    public void Table_WithAlignment()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th align="left">Left</th>
                        <th align="center">Center</th>
                        <th align="right">Right</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td align="left">1</td>
                        <td align="center">2</td>
                        <td align="right">3</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Left | Center | Right |
            | :--- | :---: | ---: |
            | 1 | 2 | 3 |
            """);
    }

    [Fact]
    public void Table_WithoutThead()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <tr>
                    <td>Cell 1</td>
                    <td>Cell 2</td>
                </tr>
                <tr>
                    <td>Cell 3</td>
                    <td>Cell 4</td>
                </tr>
            </table>
            """,
            """
            | Cell 1 | Cell 2 |
            | --- | --- |
            | Cell 3 | Cell 4 |
            """);
    }

    [Fact]
    public void Table_WithFormattedContent()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>Name</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td><strong>Bold</strong></td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Name |
            | --- |
            | **Bold** |
            """);
    }

    [Fact]
    public void Table_EscapePipeInContent()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>Header</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>a | b</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Header |
            | --- |
            | a \| b |
            """);
    }

    [Fact]
    public void Table_WithClassAndWidthStyleAttributes()
    {
        AssertHtmlToMarkdown(
            """
            <table class="table-args">
            <thead>
            <tr>
            <th style="width: 25%;">Name</th>
            <th style="width: 25%;">Type</th>
            <th>Description</th>
            </tr>
            </thead>
            <tbody>
            <tr>
            <td style="width: 25%;"><code>token</code></td>
            <td style="width: 25%;"><code>Token</code></td>
            <td>Auth token passed as an HTTP header.</td>
            </tr>
            <tr>
            <td><code>identifier</code></td>
            <td><code>Text</code></td>
            <td>The user defined unique identifier for the entity.</td>
            </tr>
            <tr>
            <td><code>type</code></td>
            <td><code>Text</code></td>
            <td>The identifier of the entity type.</td>
            </tr>
            </tbody>
            </table>
            """,
            """
            | Name | Type | Description |
            | --- | --- | --- |
            | `token` | `Token` | Auth token passed as an HTTP header. |
            | `identifier` | `Text` | The user defined unique identifier for the entity. |
            | `type` | `Text` | The identifier of the entity type. |
            """);
    }

    // --- Table alignment via CSS text-align ---

    [Fact]
    public void Table_CssTextAlign()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th style="text-align: left">Left</th>
                        <th style="text-align: center">Center</th>
                        <th style="text-align: right">Right</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>1</td>
                        <td>2</td>
                        <td>3</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Left | Center | Right |
            | :--- | :---: | ---: |
            | 1 | 2 | 3 |
            """);
    }

    [Fact]
    public void Table_CssTextAlignNoSpaces()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th style="text-align:center">H</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>D</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | :---: |
            | D |
            """);
    }

    [Fact]
    public void Table_CssTextAlignWithOtherProperties()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th style="color: red; text-align: right; font-weight: bold">H</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>D</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | ---: |
            | D |
            """);
    }

    [Fact]
    public void Table_CssTextAlignImportant()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th style="text-align: center !important">H</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>D</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | :---: |
            | D |
            """);
    }

    [Fact]
    public void Table_CssTextAlignOverridesAlignAttribute()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th align="left" style="text-align: right">H</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>D</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | ---: |
            | D |
            """);
    }

    [Fact]
    public void Table_CssTextAlignOnTd()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>H</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td style="text-align: center">D</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | --- |
            | D |
            """);
    }

    [Fact]
    public void Table_CssTextAlignInvalidValue()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th style="text-align: justify">H</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>D</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | --- |
            | D |
            """);
    }

    // --- Table thead/tbody/tfoot structure ---

    [Fact]
    public void Table_TheadAndTbody()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>H1</th>
                        <th>H2</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>A</td>
                        <td>B</td>
                    </tr>
                    <tr>
                        <td>C</td>
                        <td>D</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H1 | H2 |
            | --- | --- |
            | A | B |
            | C | D |
            """);
    }

    [Fact]
    public void Table_TheadTbodyTfoot()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>Name</th>
                        <th>Score</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>Alice</td>
                        <td>90</td>
                    </tr>
                    <tr>
                        <td>Bob</td>
                        <td>85</td>
                    </tr>
                </tbody>
                <tfoot>
                    <tr>
                        <td>Total</td>
                        <td>175</td>
                    </tr>
                </tfoot>
            </table>
            """,
            """
            | Name | Score |
            | --- | --- |
            | Alice | 90 |
            | Bob | 85 |
            | Total | 175 |
            """);
    }

    [Fact]
    public void Table_TbodyOnly()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <tbody>
                    <tr>
                        <td>A</td>
                        <td>B</td>
                    </tr>
                    <tr>
                        <td>C</td>
                        <td>D</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | A | B |
            | --- | --- |
            | C | D |
            """);
    }

    [Fact]
    public void Table_MultipleTbody()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>H</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>A</td>
                    </tr>
                </tbody>
                <tbody>
                    <tr>
                        <td>B</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | --- |
            | A |
            | B |
            """);
    }

    [Fact]
    public void Table_MixedDirectRowsAndTbodyRows()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>H</th>
                    </tr>
                </thead>
                <tr>
                    <td>A</td>
                </tr>
                <tbody>
                    <tr>
                        <td>B</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | --- |
            | A |
            | B |
            """);
    }

    [Fact]
    public void Table_TfootOnly()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>H</th>
                    </tr>
                </thead>
                <tfoot>
                    <tr>
                        <td>Footer</td>
                    </tr>
                </tfoot>
            </table>
            """,
            """
            | H |
            | --- |
            | Footer |
            """);
    }

    [Fact]
    public void Table_TfootBeforeTbody()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>H</th>
                    </tr>
                </thead>
                <tfoot>
                    <tr>
                        <td>Foot</td>
                    </tr>
                </tfoot>
                <tbody>
                    <tr>
                        <td>Body</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | --- |
            | Body |
            | Foot |
            """);
    }

    [Fact]
    public void Table_NoTheadFirstRowIsTh()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <tr>
                    <th>H1</th>
                    <th>H2</th>
                </tr>
                <tr>
                    <td>A</td>
                    <td>B</td>
                </tr>
            </table>
            """,
            """
            | H1 | H2 |
            | --- | --- |
            | A | B |
            """);
    }

    [Fact]
    public void Table_TheadWithAlignment_TbodyInheritsNone()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th style="text-align: center">Name</th>
                        <th style="text-align: right">Value</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>Item</td>
                        <td>42</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Name | Value |
            | :---: | ---: |
            | Item | 42 |
            """);
    }

    [Fact]
    public void Table_EmptyThead()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead></thead>
                <tbody>
                    <tr>
                        <td>A</td>
                        <td>B</td>
                    </tr>
                    <tr>
                        <td>C</td>
                        <td>D</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | A | B |
            | --- | --- |
            | C | D |
            """);
    }

    [Fact]
    public void Table_MixedAlignAttributeAndCss()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th align="left">Col1</th>
                        <th style="text-align: center">Col2</th>
                        <th>Col3</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>A</td>
                        <td>B</td>
                        <td>C</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Col1 | Col2 | Col3 |
            | :--- | :---: | --- |
            | A | B | C |
            """);
    }

    // --- Line breaks ---

    [Fact]
    public void LineBreak_Br()
    {
        AssertHtmlToMarkdown(
            "Line 1<br>Line 2",
            "Line 1  \nLine 2");
    }

    [Fact]
    public void LineBreak_BrSelfClosing()
    {
        AssertHtmlToMarkdown(
            "Line 1<br/>Line 2",
            "Line 1  \nLine 2");
    }

    [Fact]
    public void LineBreak_BrSelfClosingSpace()
    {
        AssertHtmlToMarkdown(
            "Line 1<br />Line 2",
            "Line 1  \nLine 2");
    }

    [Fact]
    public void LineBreak_Backslash()
    {
        AssertHtmlToMarkdown(
            "Line 1<br>Line 2",
            "Line 1\\\nLine 2",
            options: new() { LineBreakStyle = LineBreakStyle.Backslash });
    }

    // --- Character escaping ---

    [Fact]
    public void CharacterEscaping_Asterisks()
    {
        AssertHtmlToMarkdown(
            "<p>*not italic*</p>",
            "\\*not italic\\*");
    }

    [Fact]
    public void CharacterEscaping_Underscores()
    {
        AssertHtmlToMarkdown(
            "<p>_not italic_</p>",
            "\\_not italic\\_");
    }

    [Fact]
    public void CharacterEscaping_Hash()
    {
        AssertHtmlToMarkdown(
            "<p># not a heading</p>",
            "\\# not a heading");
    }

    [Fact]
    public void CharacterEscaping_Brackets()
    {
        AssertHtmlToMarkdown(
            "<p>[not a link](url)</p>",
            "\\[not a link\\](url)");
    }

    [Fact]
    public void CharacterEscaping_Backticks()
    {
        AssertHtmlToMarkdown(
            "<p>`not code`</p>",
            "\\`not code\\`");
    }

    [Fact]
    public void CharacterEscaping_OrderedListMarker()
    {
        AssertHtmlToMarkdown(
            "<p>1. not a list</p>",
            "1\\. not a list");
    }

    [Fact]
    public void CharacterEscaping_Dash()
    {
        AssertHtmlToMarkdown(
            "<p>- not a list</p>",
            "\\- not a list");
    }

    [Fact]
    public void CharacterEscaping_GreaterThan()
    {
        AssertHtmlToMarkdown(
            "<p>> not a quote</p>",
            "&gt; not a quote");
    }

    // --- Semantic / structural HTML elements ---

    [Fact]
    public void SemanticElement_Div()
    {
        AssertHtmlToMarkdown(
            "<div>content</div>",
            "content");
    }

    [Fact]
    public void SemanticElement_Article()
    {
        AssertHtmlToMarkdown(
            "<article>content</article>",
            "content");
    }

    [Fact]
    public void SemanticElement_Section()
    {
        AssertHtmlToMarkdown(
            "<section>content</section>",
            "content");
    }

    [Fact]
    public void SemanticElement_Nav()
    {
        AssertHtmlToMarkdown(
            "<nav>content</nav>",
            "content");
    }

    [Fact]
    public void SemanticElement_Main()
    {
        AssertHtmlToMarkdown(
            "<main>content</main>",
            "content");
    }

    [Fact]
    public void SemanticElement_Header()
    {
        AssertHtmlToMarkdown(
            "<header>content</header>",
            "content");
    }

    [Fact]
    public void SemanticElement_Footer()
    {
        AssertHtmlToMarkdown(
            "<footer>content</footer>",
            "content");
    }

    [Fact]
    public void SemanticElement_Aside()
    {
        AssertHtmlToMarkdown(
            "<aside>content</aside>",
            "content");
    }

    [Fact]
    public void SpanElement_ContentPreserved()
    {
        AssertHtmlToMarkdown(
            "<span>inline</span>",
            "inline");
    }

    // --- Stripped elements ---

    [Fact]
    public void StrippedElement_Script()
    {
        AssertHtmlToMarkdown(
            "<script>alert('xss')</script>",
            "");
    }

    [Fact]
    public void StrippedElement_Style()
    {
        AssertHtmlToMarkdown(
            "<style>.red { color: red; }</style>",
            "");
    }

    [Fact]
    public void StrippedElement_Noscript()
    {
        AssertHtmlToMarkdown(
            "<noscript>Enable JS</noscript>",
            "");
    }

    [Fact]
    public void StrippedElements_SurroundingContent()
    {
        AssertHtmlToMarkdown(
            "before <script>alert(1)</script> after",
            "before after");
    }

    [Theory]
    [InlineData("<script>1</script><p>a</p><style>b{}</style>b<noscript>c</noscript><i>d</i><script>2</script>", "a\n\nb*d*")]
    [InlineData("<p><script>1</script><b>a</b><style>b{}</style></p>", "**a**")]
    [InlineData("<ul><script>1</script><li><style>b{}</style>a<noscript>c</noscript></li><script>2</script><li>b</li></ul>", "- a\n- b")]
    [InlineData("<b></b><p></p><i><!-- comment --></i><p>a</p>", "a")]
    public void StrippedElements_AmongSiblings(string html, string expectedMarkdown)
    {
        AssertHtmlToMarkdown(html, expectedMarkdown);
    }

    [Theory]
    [InlineData(UnknownElementHandling.PassThrough, "a<template><b>b</b></template>c\n\nd")]
    [InlineData(UnknownElementHandling.Strip, "ac\n\nd")]
    [InlineData(UnknownElementHandling.StripKeepContent, "ac\n\nd")]
    public void Template(UnknownElementHandling handling, string expectedMarkdown)
    {
        AssertHtmlToMarkdown(
            "a<template><b>b</b></template>c<p>d</p>",
            expectedMarkdown,
            new() { UnknownElementHandling = handling });
    }

    // The text of an element written as raw HTML is written with character references, which an HTML block reads too
    [Theory]
    [InlineData("<p><x-a>https://example.com/</x-a></p><p>b</p>", "<x-a>https&#58;//example.com/</x-a>\n\nb")]
    [InlineData("<p> <script>1</script><x-a>https://example.com/</x-a> <!-- comment --></p><p>b</p>", "<x-a>https&#58;//example.com/</x-a>\n\nb")]
    [InlineData("<p><x-a>https://example.com/</x-a><x-a>b</x-a></p><p>c</p>", "<x-a>https&#58;//example.com/</x-a><x-a>b</x-a>\n\nc")]
    [InlineData("<p><x-a>https://example.com/</x-a> b</p><p>c</p>", "<x-a>https&#58;//example.com/</x-a> b\n\nc")]
    [InlineData("<p><b>https://example.com/</b></p><p>b</p>", "**https\\://example.com/**\n\nb")]
    public void Paragraph_SingleRawHtmlElement(string html, string expectedMarkdown)
    {
        AssertHtmlToMarkdown(html, expectedMarkdown);
    }

    // --- Unknown element handling ---

    [Fact]
    public void UnknownElement_PassThrough()
    {
        AssertHtmlToMarkdown(
            """<video src="video.mp4">fallback</video>""",
            """<video src="video.mp4">fallback</video>""",
            options: new() { UnknownElementHandling = UnknownElementHandling.PassThrough });
    }

    [Fact]
    public void UnknownElement_Strip()
    {
        AssertHtmlToMarkdown(
            """<video src="video.mp4">fallback</video>""",
            "",
            options: new() { UnknownElementHandling = UnknownElementHandling.Strip });
    }

    [Fact]
    public void UnknownElement_StripKeepContent()
    {
        AssertHtmlToMarkdown(
            """<video src="video.mp4">fallback</video>""",
            "fallback",
            options: new() { UnknownElementHandling = UnknownElementHandling.StripKeepContent });
    }

    // --- HTML entities ---

    [Fact]
    public void HtmlEntity_Amp()
    {
        AssertHtmlToMarkdown(
            "&amp;",
            "&");
    }

    [Fact]
    public void HtmlEntity_Lt()
    {
        AssertHtmlToMarkdown(
            "&lt;",
            "&lt;");
    }

    [Fact]
    public void HtmlEntity_Gt()
    {
        AssertHtmlToMarkdown(
            "&gt;",
            "&gt;");
    }

    [Fact]
    public void HtmlEntity_Quot()
    {
        AssertHtmlToMarkdown(
            "&quot;",
            "\"");
    }

    // --- Nested and complex structures ---

    [Fact]
    public void NestedStrong_Collapsed()
    {
        AssertHtmlToMarkdown(
            "<strong><strong>bold</strong></strong>",
            "**bold**");
    }

    [Fact]
    public void AdjacentInlineElements()
    {
        AssertHtmlToMarkdown(
            "<strong>bold</strong> and <em>italic</em>",
            "**bold** and *italic*");
    }

    [Fact]
    public void MixedBlockAndInline()
    {
        AssertHtmlToMarkdown(
            """
            <h1>Title</h1>
            <p>Paragraph with <strong>bold</strong> and <a href="url">link</a>.</p>
            """,
            """
            # Title

            Paragraph with **bold** and [link](url).
            """);
    }

    [Fact]
    public void ComplexDocument()
    {
        AssertHtmlToMarkdown(
            """
            <h1>Title</h1>
            <p>Intro paragraph.</p>
            <h2>Section</h2>
            <ul>
                <li>Item 1</li>
                <li>Item 2</li>
            </ul>
            <blockquote>
                <p>A quote.</p>
            </blockquote>
            <pre><code>code</code></pre>
            """,
            """
            # Title

            Intro paragraph.

            ## Section

            - Item 1
            - Item 2

            > A quote.

            ```
            code
            ```
            """);
    }

    // --- Definition lists ---

    [Fact]
    public void DefinitionList()
    {
        AssertHtmlToMarkdown(
            """
            <dl>
                <dt>Term</dt>
                <dd>Definition</dd>
            </dl>
            """,
            """
            Term
            :   Definition
            """);
    }

    // --- Figure / Figcaption ---

    [Fact]
    public void Figure_WithImage()
    {
        AssertHtmlToMarkdown(
            """
            <figure>
                <img src="img.png" alt="alt">
                <figcaption>Caption</figcaption>
            </figure>
            """,
            """
            ![alt](img.png)

            Caption
            """);
    }

    // --- Whitespace handling ---

    [Fact]
    public void Whitespace_ExtraSpacesCollapsed()
    {
        AssertHtmlToMarkdown(
            "<p>hello    world</p>",
            "hello world");
    }

    [Fact]
    public void Whitespace_PreservedInPre()
    {
        AssertHtmlToMarkdown(
            "<pre><code>  indented\n    more indented</code></pre>",
            """
            ```
              indented
                more indented
            ```
            """);
    }

    [Fact]
    public void Whitespace_NoExtraBlankLines()
    {
        AssertHtmlToMarkdown(
            "<p>First</p>\n\n\n\n<p>Second</p>",
            """
            First

            Second
            """);
    }

    // --- Malformed HTML ---

    [Fact]
    public void MalformedHtml_UnclosedTags()
    {
        var result = HtmlToMarkdown.Convert("<p>unclosed paragraph<p>another");
        Assert.NotNull(result);
    }

    [Fact]
    public void MalformedHtml_NestedParagraphs()
    {
        var result = HtmlToMarkdown.Convert("<p><p>nested</p></p>");
        Assert.Contains("nested", result);
    }

    // --- Sub/Sup (pass-through by default) ---

    [Fact]
    public void SubSup_PassThrough_Sub()
    {
        AssertHtmlToMarkdown(
            "<sub>sub</sub>",
            "<sub>sub</sub>");
    }

    [Fact]
    public void SubSup_PassThrough_Sup()
    {
        AssertHtmlToMarkdown(
            "<sup>sup</sup>",
            "<sup>sup</sup>");
    }

    [Fact]
    public void SubSup_StripKeepContent_Sub()
    {
        AssertHtmlToMarkdown(
            "<sub>sub</sub>",
            "sub",
            options: new() { UnknownElementHandling = UnknownElementHandling.StripKeepContent });
    }

    [Fact]
    public void SubSup_StripKeepContent_Sup()
    {
        AssertHtmlToMarkdown(
            "<sup>sup</sup>",
            "sup",
            options: new() { UnknownElementHandling = UnknownElementHandling.StripKeepContent });
    }

    // =========================================================================
    // Complex / edge-case tests
    // =========================================================================

    // --- Inline code edge cases ---

    [Fact]
    public void InlineCode_SingleBacktick()
    {
        AssertHtmlToMarkdown(
            "<code>`</code>",
            "`` ` ``");
    }

    [Fact]
    public void InlineCode_MultipleConsecutiveBackticks()
    {
        AssertHtmlToMarkdown(
            "<code>``</code>",
            "``` `` ```");
    }

    [Fact]
    public void InlineCode_ThreeBackticksInMiddle()
    {
        AssertHtmlToMarkdown(
            "<code>use ``` for code</code>",
            "````use ``` for code````");
    }

    [Fact]
    public void InlineCode_MixedBacktickLengths()
    {
        AssertHtmlToMarkdown(
            "<code>`one` and ``two``</code>",
            "``` `one` and ``two`` ```");
    }

    [Fact]
    public void InlineCode_LeadingAndTrailingSpaces()
    {
        AssertHtmlToMarkdown(
            "<code>a b</code>",
            "`a b`");
    }

    [Fact]
    public void InlineCode_EmptyContent()
    {
        AssertHtmlToMarkdown(
            "<code></code>",
            "");
    }

    [Fact]
    public void InlineCode_OnlySpaces()
    {
        AssertHtmlToMarkdown(
            "<code> </code>",
            "` `");
    }

    // --- Code blocks with backticks/tildes in content ---

    [Fact]
    public void CodeBlock_ContentContainsTripleBackticks()
    {
        AssertHtmlToMarkdown(
            "<pre><code>```\nsome code\n```</code></pre>",
            """
            ````
            ```
            some code
            ```
            ````
            """);
    }

    [Fact]
    public void CodeBlock_ContentContainsQuadrupleBackticks()
    {
        AssertHtmlToMarkdown(
            "<pre><code>````\nsome code\n````</code></pre>",
            """
            `````
            ````
            some code
            ````
            `````
            """);
    }

    [Fact]
    public void CodeBlock_ContentContainsMixedBacktickRuns()
    {
        AssertHtmlToMarkdown(
            "<pre><code>``` and `````</code></pre>",
            """
            ``````
            ``` and `````
            ``````
            """);
    }

    [Fact]
    public void CodeBlock_ContentContainsTildes_WithTildeFence()
    {
        AssertHtmlToMarkdown(
            "<pre><code>~~~ not a fence</code></pre>",
            """
            ~~~~
            ~~~ not a fence
            ~~~~
            """,
            options: new() { CodeBlockFenceCharacter = '~' });
    }

    [Fact]
    public void CodeBlock_EmptyContent()
    {
        AssertHtmlToMarkdown(
            "<pre><code></code></pre>",
            """
            ```

            ```
            """);
    }

    [Fact]
    public void CodeBlock_SingleBlankLine()
    {
        AssertHtmlToMarkdown(
            "<pre><code>\n</code></pre>",
            """
            ```

            ```
            """);
    }

    [Fact]
    public void CodeBlock_PreservesLeadingWhitespace()
    {
        AssertHtmlToMarkdown(
            "<pre><code>    indented\n  also indented\nnot indented</code></pre>",
            """
            ```
                indented
              also indented
            not indented
            ```
            """);
    }

    [Fact]
    public void CodeBlock_PreservesBlankLines()
    {
        AssertHtmlToMarkdown(
            "<pre><code>line 1\n\nline 3\n\n\nline 6</code></pre>",
            "```\nline 1\n\nline 3\n\n\nline 6\n```");
    }

    [Fact]
    public void CodeBlock_LanguageClass_DashInName()
    {
        AssertHtmlToMarkdown(
            """<pre><code class="language-c-sharp">var x = 1;</code></pre>""",
            """
            ```c-sharp
            var x = 1;
            ```
            """);
    }

    [Fact]
    public void CodeBlock_MultipleClasses_LanguageExtracted()
    {
        AssertHtmlToMarkdown(
            """<pre><code class="highlight language-python">print('hi')</code></pre>""",
            """
            ```python
            print('hi')
            ```
            """);
    }

    // --- Code block inside nested list ---

    [Fact]
    public void NestedList_WithCodeBlock()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>Item 1<pre><code>code here</code></pre></li>
                <li>Item 2</li>
            </ul>
            """,
            """
            - Item 1

              ```
              code here
              ```

            - Item 2
            """);
    }

    [Fact]
    public void NestedList_WithCodeBlockContainingBackticks()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>Example:<pre><code>use ``` for fenced code</code></pre></li>
            </ul>
            """,
            """
            - Example:

              ````
              use ``` for fenced code
              ````
            """);
    }

    [Fact]
    public void DeeplyNestedList_WithCodeBlock()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>L1
                    <ul>
                        <li>L2<pre><code>nested code</code></pre></li>
                    </ul>
                </li>
            </ul>
            """,
            """
            - L1
              - L2

                ```
                nested code
                ```
            """);
    }

    [Fact]
    public void OrderedList_WithCodeBlock()
    {
        AssertHtmlToMarkdown(
            """
            <ol>
                <li>
                    <p>Step one</p>
                    <pre><code class="language-bash">echo hello</code></pre>
                </li>
                <li><p>Step two</p></li>
            </ol>
            """,
            """
            1. Step one

               ```bash
               echo hello
               ```

            2. Step two
            """);
    }

    // --- Blockquote complex scenarios ---

    [Fact]
    public void Blockquote_WithCodeBlock()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <pre><code>code in quote</code></pre>
            </blockquote>
            """,
            """
            > ```
            > code in quote
            > ```
            """);
    }

    [Fact]
    public void Blockquote_WithHeadingAndParagraph()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <h2>Title</h2>
                <p>Some text</p>
            </blockquote>
            """,
            """
            > ## Title
            >
            > Some text
            """);
    }

    [Fact]
    public void Blockquote_ThreeLevelsDeep()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <blockquote>
                    <blockquote>
                        <p>Deep</p>
                    </blockquote>
                </blockquote>
            </blockquote>
            """,
            "> > > Deep");
    }

    [Fact]
    public void Blockquote_WithNestedList()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <ol>
                    <li>First
                        <ul>
                            <li>Nested</li>
                        </ul>
                    </li>
                    <li>Second</li>
                </ol>
            </blockquote>
            """,
            """
            > 1. First
            >    - Nested
            > 2. Second
            """);
    }

    [Fact]
    public void Blockquote_NestedWithCodeBlock()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <blockquote>
                    <pre><code>nested code</code></pre>
                </blockquote>
            </blockquote>
            """,
            """
            > > ```
            > > nested code
            > > ```
            """);
    }

    // --- Table complex scenarios ---

    [Fact]
    public void Table_SingleColumn()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>Only</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>Cell</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Only |
            | --- |
            | Cell |
            """);
    }

    [Fact]
    public void Table_EmptyCells()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>H1</th>
                        <th>H2</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td></td>
                        <td>data</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H1 | H2 |
            | --- | --- |
            |  | data |
            """);
    }

    [Fact]
    public void Table_CellWithLink()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>Name</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td><a href="https://example.com">Link</a></td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Name |
            | --- |
            | [Link](https://example.com) |
            """);
    }

    [Fact]
    public void Table_CellWithInlineCode()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>Code</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td><code>var x = 1</code></td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Code |
            | --- |
            | `var x = 1` |
            """);
    }

    [Fact]
    public void Table_CellWithLineBreak()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>H</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>line1<br>line2</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | --- |
            | line1<br>line2 |
            """);
    }

    [Fact]
    public void Table_ManyColumns()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>A</th>
                        <th>B</th>
                        <th>C</th>
                        <th>D</th>
                        <th>E</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>1</td>
                        <td>2</td>
                        <td>3</td>
                        <td>4</td>
                        <td>5</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | A | B | C | D | E |
            | --- | --- | --- | --- | --- |
            | 1 | 2 | 3 | 4 | 5 |
            """);
    }

    [Fact]
    public void Table_MultipleBodyRows()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <thead>
                    <tr>
                        <th>H</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>R1</td>
                    </tr>
                    <tr>
                        <td>R2</td>
                    </tr>
                    <tr>
                        <td>R3</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | H |
            | --- |
            | R1 |
            | R2 |
            | R3 |
            """);
    }

    [Fact]
    public void Table_IgnoresRowsFromNestedTables()
    {
        AssertHtmlToMarkdown(
            """
            <table>
                <caption>
                    <table>
                        <tbody>
                            <tr>
                                <td>Nested row</td>
                            </tr>
                        </tbody>
                    </table>
                </caption>
                <thead>
                    <tr>
                        <th>Outer</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>Outer row</td>
                    </tr>
                </tbody>
            </table>
            """,
            """
            | Nested row |
            | --- |

            | Outer |
            | --- |
            | Outer row |
            """);
    }

    // --- Nested inline formatting edge cases ---

    [Fact]
    public void Emphasis_InsideStrong()
    {
        AssertHtmlToMarkdown(
            "<strong>bold <em>and italic</em> here</strong>",
            "**bold *and italic* here**");
    }

    [Fact]
    public void Strong_InsideEmphasis()
    {
        AssertHtmlToMarkdown(
            "<em>italic <strong>and bold</strong> here</em>",
            "*italic **and bold** here*");
    }

    [Fact]
    public void Strikethrough_WithEmphasis()
    {
        AssertHtmlToMarkdown(
            "<del><em>deleted italic</em></del>",
            "~~*deleted italic*~~");
    }

    [Fact]
    public void Link_ContainingCode()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com"><code>code</code></a>""",
            "[`code`](https://example.com)");
    }

    [Fact]
    public void Link_ContainingImage()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com"><img src="img.png" alt="alt"></a>""",
            "[![alt](img.png)](https://example.com)");
    }

    [Fact]
    public void Link_ContainingEmphasisAndCode()
    {
        AssertHtmlToMarkdown(
            """<a href="url"><strong>bold</strong> and <code>code</code></a>""",
            "[**bold** and `code`](url)");
    }

    [Fact]
    public void Emphasis_SurroundingLink()
    {
        AssertHtmlToMarkdown(
            """<em><a href="url">link text</a></em>""",
            "*[link text](url)*");
    }

    [Fact]
    public void Strong_SurroundingLink()
    {
        AssertHtmlToMarkdown(
            """<strong><a href="url">link text</a></strong>""",
            "**[link text](url)**");
    }

    // --- Lists complex edge cases ---

    [Fact]
    public void List_ItemWithMultipleParagraphs()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>
                    <p>First paragraph</p>
                    <p>Second paragraph</p>
                </li>
                <li><p>Another item</p></li>
            </ul>
            """,
            """
            - First paragraph

              Second paragraph

            - Another item
            """);
    }

    [Fact]
    public void List_ItemWithBlockquote()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>
                    <p>Item</p>
                    <blockquote><p>Quoted</p></blockquote>
                </li>
            </ul>
            """,
            """
            - Item

              > Quoted
            """);
    }

    [Fact]
    public void List_ItemWithHeading()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>
                    <h3>Heading in list</h3>
                    <p>Text after heading</p>
                </li>
            </ul>
            """,
            """
            - ### Heading in list

              Text after heading
            """);
    }

    [Fact]
    public void OrderedList_LargeNumbers()
    {
        AssertHtmlToMarkdown(
            """
            <ol start="99">
                <li>Ninety-nine</li>
                <li>One hundred</li>
            </ol>
            """,
            """
            99. Ninety-nine
            100. One hundred
            """);
    }

    [Fact]
    public void NestedList_FourLevelsDeep()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>L1
                    <ul>
                        <li>L2
                            <ul>
                                <li>L3
                                    <ul>
                                        <li>L4</li>
                                    </ul>
                                </li>
                            </ul>
                        </li>
                    </ul>
                </li>
            </ul>
            """,
            """
            - L1
              - L2
                - L3
                  - L4
            """);
    }

    [Fact]
    public void NestedList_MixedOrderedUnorderedDeeply()
    {
        AssertHtmlToMarkdown(
            """
            <ol>
                <li>Ordered 1
                    <ul>
                        <li>Unordered A
                            <ol>
                                <li>Ordered i</li>
                                <li>Ordered ii</li>
                            </ol>
                        </li>
                    </ul>
                </li>
                <li>Ordered 2</li>
            </ol>
            """,
            """
            1. Ordered 1
               - Unordered A
                 1. Ordered i
                 2. Ordered ii
            2. Ordered 2
            """);
    }

    [Fact]
    public void List_ItemWithInlineFormatting()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li><strong>Bold</strong> item with <em>italic</em> and <code>code</code></li>
            </ul>
            """,
            "- **Bold** item with *italic* and `code`");
    }

    [Fact]
    public void List_ItemWithLink()
    {
        AssertHtmlToMarkdown(
            """
            <ol>
                <li>See <a href="https://example.com">this link</a> for details</li>
            </ol>
            """,
            "1. See [this link](https://example.com) for details");
    }

    // --- Character escaping edge cases ---

    [Fact]
    public void CharacterEscaping_PercentSign()
    {
        AssertHtmlToMarkdown(
            "<p>100% done</p>",
            "100% done");
    }

    [Fact]
    public void CharacterEscaping_DollarSign()
    {
        AssertHtmlToMarkdown(
            "<p>price: $100</p>",
            "price: $100");
    }

    [Fact]
    public void CharacterEscaping_Pipes()
    {
        AssertHtmlToMarkdown(
            "<p>a | b | c</p>",
            "a \\| b \\| c");
    }

    [Fact]
    public void CharacterEscaping_Tildes()
    {
        AssertHtmlToMarkdown(
            "<p>~~not strikethrough~~</p>",
            "\\~\\~not strikethrough\\~\\~");
    }

    [Fact]
    public void CharacterEscaping_TripleDash()
    {
        AssertHtmlToMarkdown(
            "<p>use --- for hr</p>",
            "use \\-\\-\\- for hr");
    }

    [Fact]
    public void CharacterEscaping_BackslashInText()
    {
        AssertHtmlToMarkdown(
            "<p>path\\to\\file</p>",
            "path\\\\to\\\\file");
    }

    [Fact]
    public void CharacterEscaping_UrlsNotEscaped()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com/path?a=1&amp;b=2#section">text</a>""",
            "[text](https://example.com/path?a=1&b=2#section)");
    }

    [Fact]
    public void CharacterEscaping_InsideCodeNotEscaped()
    {
        AssertHtmlToMarkdown(
            "<code>*not emphasis*</code>",
            "`*not emphasis*`");
    }

    [Fact]
    public void CharacterEscaping_ImageAltText()
    {
        AssertHtmlToMarkdown(
            """<img src="star.png" alt="Photo of a * star">""",
            "![Photo of a \\* star](star.png)");
    }

    // --- Links edge cases ---

    [Fact]
    public void Link_WithSpecialCharsInText()
    {
        AssertHtmlToMarkdown(
            """<a href="url">text [with brackets]</a>""",
            "[text \\[with brackets\\]](url)");
    }

    [Fact]
    public void Link_UrlWithSpaces()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com/my%20page">text</a>""",
            "[text](https://example.com/my%20page)");
    }

    [Fact]
    public void Link_UrlWithQuotesInTitle()
    {
        AssertHtmlToMarkdown(
            """<a href="url" title="a &quot;quoted&quot; title">text</a>""",
            """[text](url "a \"quoted\" title")""");
    }

    [Fact]
    public void Link_NestedAnchors_InnerLinkOnly()
    {
        var result = HtmlToMarkdown.Convert("""<a href="outer">text <a href="inner">inner</a> more</a>""");
        Assert.NotNull(result);
    }

    // --- Image edge cases ---

    [Fact]
    public void Image_AltWithSpecialChars()
    {
        AssertHtmlToMarkdown(
            """<img src="img.png" alt="a &quot;quoted&quot; image">""",
            """![a "quoted" image](img.png)""");
    }

    [Fact]
    public void Image_NoSrc()
    {
        AssertHtmlToMarkdown(
            """<img alt="orphan">""",
            "");
    }

    [Fact]
    public void Image_InParagraph()
    {
        AssertHtmlToMarkdown(
            """<p>Before <img src="img.png" alt="alt"> after</p>""",
            "Before ![alt](img.png) after");
    }

    // --- Whitespace edge cases ---

    [Fact]
    public void Whitespace_TabsCollapsedOutsidePre()
    {
        AssertHtmlToMarkdown(
            "<p>hello\t\tworld</p>",
            "hello world");
    }

    [Fact]
    public void Whitespace_NewlinesCollapsedOutsidePre()
    {
        AssertHtmlToMarkdown(
            "<p>hello\n\nworld</p>",
            "hello world");
    }

    [Fact]
    public void Whitespace_PreservesTabsInPre()
    {
        AssertHtmlToMarkdown(
            "<pre><code>if true:\n\tindented</code></pre>",
            "```\nif true:\n\tindented\n```");
    }

    [Theory]
    [InlineData("<p>a b c</p>", "a b c")]
    [InlineData("<p>a\tb</p>", "a b")]
    [InlineData("<p>a\nb</p>", "a b")]
    [InlineData("<p>a&#x2003;b</p>", "a\u2003b")]
    [InlineData("<p>a&#x3000;b</p>", "a\u3000b")]
    [InlineData("<p>a&#x2003; b</p>", "a\u2003 b")]
    [InlineData("<p>a&nbsp;b</p>", "a\u00A0b")]
    [InlineData("<p>a&nbsp;&nbsp;b</p>", "a\u00A0\u00A0b")]
    public void Whitespace_SingleWhitespaceCharacters(string html, string expected)
    {
        AssertHtmlToMarkdown(html, expected);
    }

    [Theory]
    [InlineData("<p>plain text</p>", "plain text")]
    [InlineData("<p>*a*</p>", "\\*a\\*")]
    [InlineData("<p>a_b_c</p>", "a\\_b\\_c")]
    [InlineData("<p>[]|`\\</p>", "\\[\\]\\|\\`\\\\")]
    [InlineData("<p>a &lt;b&gt; c</p>", "a &lt;b&gt; c")]
    [InlineData("<p>a-b -- c-</p>", "a-b \\-\\- c-")]
    [InlineData("<p>- a</p>", "\\- a")]
    [InlineData("<p># a #b</p>", "\\# a #b")]
    [InlineData("<p>+ a ++b</p>", "\\+ a ++b")]
    [InlineData("<p>~a~~b~</p>", "\\~a\\~\\~b\\~")]
    [InlineData("<p>a^b</p>", "a^b")]
    [InlineData("<p>&amp;a &amp; &amp;#1</p>", "&amp;a & &amp;#1")]
    [InlineData("<p>text ending with *</p>", "text ending with \\*")]
    public void CharacterEscaping_SpecialCharactersInText(string html, string expected)
    {
        AssertHtmlToMarkdown(html, expected);
    }

    [Fact]
    public void Whitespace_BetweenInlineElements()
    {
        AssertHtmlToMarkdown(
            "<em>a</em> <em>b</em> <em>c</em>",
            "*a* *b* *c*");
    }

    [Fact]
    public void Whitespace_NoSpaceBetweenAdjacentInline()
    {
        AssertHtmlToMarkdown(
            "<em>a</em><em>b</em>",
            "*ab*");
    }

    // --- Definition list edge cases ---

    [Fact]
    public void DefinitionList_MultipleTerms()
    {
        AssertHtmlToMarkdown(
            """
            <dl>
                <dt>Term 1</dt>
                <dd>Def 1</dd>
                <dt>Term 2</dt>
                <dd>Def 2</dd>
            </dl>
            """,
            """
            Term 1
            :   Def 1

            Term 2
            :   Def 2
            """);
    }

    [Fact]
    public void DefinitionList_MultipleDefinitionsPerTerm()
    {
        AssertHtmlToMarkdown(
            """
            <dl>
                <dt>Term</dt>
                <dd>Def A</dd>
                <dd>Def B</dd>
            </dl>
            """,
            """
            Term
            :   Def A
            :   Def B
            """);
    }

    [Fact]
    public void DefinitionList_WithFormatting()
    {
        AssertHtmlToMarkdown(
            """
            <dl>
                <dt><strong>Bold Term</strong></dt>
                <dd>A <em>definition</em> with formatting</dd>
            </dl>
            """,
            """
            **Bold Term**
            :   A *definition* with formatting
            """);
    }

    // --- Deeply nested complex structures ---

    [Fact]
    public void Blockquote_ContainingList_ContainingCodeBlock()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <ul>
                    <li>Item:<pre><code>code</code></pre></li>
                </ul>
            </blockquote>
            """,
            """
            > - Item:
            >
            >   ```
            >   code
            >   ```
            """);
    }

    [Fact]
    public void Blockquote_ContainingTable()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <table>
                    <thead>
                        <tr>
                            <th>H</th>
                        </tr>
                    </thead>
                    <tbody>
                        <tr>
                            <td>D</td>
                        </tr>
                    </tbody>
                </table>
            </blockquote>
            """,
            """
            > | H |
            > | --- |
            > | D |
            """);
    }

    [Fact]
    public void List_ContainingBlockquote_ContainingList()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>
                    <blockquote>
                        <ul>
                            <li>Nested in quote in list</li>
                        </ul>
                    </blockquote>
                </li>
            </ul>
            """,
            "- > - Nested in quote in list");
    }

    [Fact]
    public void ComplexDocument_AllFeatures()
    {
        AssertHtmlToMarkdown(
            """
            <h1>Project README</h1>
            <p>This is a <strong>complex</strong> document with <em>many</em> features.</p>
            <h2>Installation</h2>
            <pre><code class="language-bash">npm install my-package</code></pre>
            <h2>Usage</h2>
            <ol>
                <li>
                    <p>Import the module:</p>
                    <pre><code class="language-js">import { foo } from 'bar';</code></pre>
                </li>
                <li>
                    <p>Call the function:</p>
                    <pre><code class="language-js">foo();</code></pre>
                </li>
            </ol>
            <blockquote>
                <p><strong>Note:</strong> This is important.</p>
            </blockquote>
            <h2>Features</h2>
            <table>
                <thead>
                    <tr>
                        <th>Feature</th>
                        <th>Status</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <td>Core</td>
                        <td>Done</td>
                    </tr>
                    <tr>
                        <td>Extras</td>
                        <td><del>Pending</del></td>
                    </tr>
                </tbody>
            </table>
            <h2>Links</h2>
            <ul>
                <li><a href="https://example.com">Homepage</a></li>
                <li><a href="https://docs.example.com">Documentation</a></li>
            </ul>
            """,
            """
            # Project README

            This is a **complex** document with *many* features.

            ## Installation

            ```bash
            npm install my-package
            ```

            ## Usage

            1. Import the module:

               ```js
               import { foo } from 'bar';
               ```

            2. Call the function:

               ```js
               foo();
               ```

            > **Note:** This is important.

            ## Features

            | Feature | Status |
            | --- | --- |
            | Core | Done |
            | Extras | ~~Pending~~ |

            ## Links

            - [Homepage](https://example.com)
            - [Documentation](https://docs.example.com)
            """);
    }

    // --- Multiple block elements separated correctly ---

    [Fact]
    public void BlockSeparation_HeadingAfterParagraph()
    {
        AssertHtmlToMarkdown(
            "<p>text</p><h1>Heading</h1>",
            """
            text

            # Heading
            """);
    }

    [Fact]
    public void BlockSeparation_ListAfterParagraph()
    {
        AssertHtmlToMarkdown(
            """
            <p>text</p>
            <ul>
                <li>item</li>
            </ul>
            """,
            """
            text

            - item
            """);
    }

    [Fact]
    public void BlockSeparation_CodeBlockAfterList()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>item</li>
            </ul>
            <pre><code>code</code></pre>
            """,
            """
            - item

            ```
            code
            ```
            """);
    }

    [Fact]
    public void BlockSeparation_HrBetweenParagraphs()
    {
        AssertHtmlToMarkdown(
            "<p>above</p><hr><p>below</p>",
            """
            above

            ---

            below
            """);
    }

    [Fact]
    public void BlockSeparation_BlockquoteAfterCodeBlock()
    {
        AssertHtmlToMarkdown(
            """
            <pre><code>code</code></pre>
            <blockquote>
                <p>quote</p>
            </blockquote>
            """,
            """
            ```
            code
            ```

            > quote
            """);
    }

    // --- Unicode and special content ---

    [Fact]
    public void Unicode_Emoji()
    {
        AssertHtmlToMarkdown(
            "<p>Hello \ud83d\ude00 world</p>",
            "Hello \ud83d\ude00 world");
    }

    [Fact]
    public void Unicode_CJK()
    {
        AssertHtmlToMarkdown(
            "<p>\u4f60\u597d\u4e16\u754c</p>",
            "\u4f60\u597d\u4e16\u754c");
    }

    [Fact]
    public void Unicode_RTL()
    {
        AssertHtmlToMarkdown(
            "<p>\u0645\u0631\u062d\u0628\u0627</p>",
            "\u0645\u0631\u062d\u0628\u0627");
    }

    [Fact]
    public void NonBreakingSpace()
    {
        var result = HtmlToMarkdown.Convert("<p>hello&nbsp;world</p>");
        Assert.Contains("hello", result);
        Assert.Contains("world", result);
    }

    // --- Simple punctuation ---

    [Fact]
    public void SimplePunctuation_DisabledByDefault()
    {
        AssertHtmlToMarkdown(
            "<p>“Hello”</p>",
            "“Hello”");
    }

    [Fact]
    public void SimplePunctuation_ReplacesRequestedSequences()
    {
        AssertHtmlToMarkdown(
            "<p>“Hello” ‘Hello’ — – … « »</p>",
            "\"Hello\" 'Hello' \\-\\-\\- \\-\\- ... &lt;&lt; &gt;&gt;",
            options: new() { UseSimplePunctuation = true });
    }

    [Fact]
    public void SimplePunctuation_WorksAcrossInlineNodes()
    {
        AssertHtmlToMarkdown(
            "<p>“Hello <em>world</em>”</p>",
            "\"Hello *world*\"",
            options: new() { UseSimplePunctuation = true });
    }

    [Fact]
    public void SimplePunctuation_DoesNotAffectInlineCode()
    {
        AssertHtmlToMarkdown(
            "<p><code>“Hello” — … « »</code></p>",
            "`“Hello” — … « »`",
            options: new() { UseSimplePunctuation = true });
    }

    [Fact]
    public void SimplePunctuation_DoesNotAffectCodeBlocks()
    {
        AssertHtmlToMarkdown(
            "<pre><code>“Hello” — … « »</code></pre>",
            "```\n“Hello” — … « »\n```",
            options: new() { UseSimplePunctuation = true });
    }

    [Fact]
    public void EmojiShortcode_DoesNotAffectInlineCode()
    {
        AssertHtmlToMarkdown(
            "<p>I ❤️ <code>❤️</code></p>",
            "I :heart: `❤️`",
            options: new() { EmojiShortcodeMode = EmojiShortcodeMode.GitHub });
    }

    [Fact]
    public void EmojiShortcode_DoesNotAffectCodeBlocks()
    {
        AssertHtmlToMarkdown(
            "<pre><code>I ❤️ Markdown</code></pre>",
            "```\nI ❤️ Markdown\n```",
            options: new() { EmojiShortcodeMode = EmojiShortcodeMode.GitHub });
    }

    // --- Consecutive same-type elements ---

    [Fact]
    public void ConsecutiveBlockquotes()
    {
        AssertHtmlToMarkdown(
            """
            <blockquote>
                <p>Quote 1</p>
            </blockquote>
            <blockquote>
                <p>Quote 2</p>
            </blockquote>
            """,
            """
            > Quote 1

            > Quote 2
            """);
    }

    [Fact]
    public void ConsecutiveCodeBlocks()
    {
        AssertHtmlToMarkdown(
            """
            <pre><code>block 1</code></pre>
            <pre><code>block 2</code></pre>
            """,
            """
            ```
            block 1
            ```

            ```
            block 2
            ```
            """);
    }

    [Fact]
    public void ConsecutiveLists()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li>A</li>
            </ul>
            <ul>
                <li>B</li>
            </ul>
            """,
            """
            - A

            * B
            """);
    }

    [Fact]
    public void ConsecutiveHeadings()
    {
        AssertHtmlToMarkdown(
            "<h1>Title</h1><h2>Subtitle</h2>",
            """
            # Title

            ## Subtitle
            """);
    }

    // --- Task list edge cases ---

    [Fact]
    public void TaskList_InOrderedList()
    {
        AssertHtmlToMarkdown(
            """
            <ol>
                <li><input type="checkbox" disabled> Task A</li>
                <li><input type="checkbox" checked disabled> Task B</li>
            </ol>
            """,
            """
            1. [ ] Task A
            2. [x] Task B
            """);
    }

    [Fact]
    public void TaskList_NestedWithRegularItems()
    {
        AssertHtmlToMarkdown(
            """
            <ul>
                <li><input type="checkbox" disabled> Parent task
                    <ul>
                        <li><input type="checkbox" checked disabled> Sub-task done</li>
                        <li>Not a task</li>
                    </ul>
                </li>
            </ul>
            """,
            """
            - [ ] Parent task
              - [x] Sub-task done
              - Not a task
            """);
    }

    // --- Mixed content that interleaves inline and block ---

    [Fact]
    public void Paragraph_ContainingOnlyImage()
    {
        AssertHtmlToMarkdown(
            """<p><img src="img.png" alt="alt"></p>""",
            "![alt](img.png)");
    }

    [Fact]
    public void Paragraph_ContainingOnlyLink()
    {
        AssertHtmlToMarkdown(
            """<p><a href="url">text</a></p>""",
            "[text](url)");
    }

    [Fact]
    public void Div_ContainingMultipleBlocks()
    {
        AssertHtmlToMarkdown(
            """
            <div>
                <h2>Title</h2>
                <p>Paragraph</p>
                <ul>
                    <li>Item</li>
                </ul>
            </div>
            """,
            """
            ## Title

            Paragraph

            - Item
            """);
    }

    // --- Pre/code variations ---

    [Fact]
    public void Pre_WithLanguageOnPreTag()
    {
        AssertHtmlToMarkdown(
            """<pre class="language-ruby"><code>puts 'hello'</code></pre>""",
            """
            ```ruby
            puts 'hello'
            ```
            """);
    }

    [Fact]
    public void Pre_WithDataLanguageAttribute()
    {
        AssertHtmlToMarkdown(
            """<pre><code data-language="go">fmt.Println("hi")</code></pre>""",
            """
            ```go
            fmt.Println("hi")
            ```
            """);
    }

    [Fact]
    public void Code_InsidePreWithExtraElements()
    {
        AssertHtmlToMarkdown(
            """<pre><code><span class="keyword">var</span> x = <span class="number">1</span>;</code></pre>""",
            """
            ```
            var x = 1;
            ```
            """);
    }

    [Fact]
    public void CodeBlock_ContainsHtmlTags()
    {
        AssertHtmlToMarkdown(
            "<pre><code>&lt;div class=&quot;foo&quot;&gt;bar&lt;/div&gt;</code></pre>",
            """
            ```
            <div class="foo">bar</div>
            ```
            """);
    }

    // --- Stripped elements inside passed-through unknown elements ---

    [Fact]
    public void UnknownElement_PassThrough_StripsNestedScript()
    {
        AssertHtmlToMarkdown(
            "<foo><script>alert(1)</script></foo>",
            "<foo></foo>");
    }

    [Fact]
    public void UnknownElement_PassThrough_StripsDeeplyNestedScript()
    {
        AssertHtmlToMarkdown(
            "<custom-el><div><script>alert(1)</script></div></custom-el>",
            "<custom-el><div></div></custom-el>");
    }

    [Theory]
    [InlineData("style", "body{color:red}")]
    [InlineData("noscript", "<b>no js</b>")]
    public void UnknownElement_PassThrough_StripsNestedStyleAndNoscript(string tagName, string content)
    {
        AssertHtmlToMarkdown(
            $"<foo><{tagName}>{content}</{tagName}></foo>",
            "<foo></foo>");
    }

    [Fact]
    public void UnknownElement_PassThrough_KeepsSurroundingContent()
    {
        AssertHtmlToMarkdown(
            "<foo>before<script>alert(1)</script>after</foo>",
            "<foo>beforeafter</foo>");
    }

    [Fact]
    public void UnknownElement_PassThrough_WithoutStrippedElementsIsUnchanged()
    {
        AssertHtmlToMarkdown(
            """<foo bar="baz">content</foo>""",
            """<foo bar="baz">content</foo>""");
    }

    // --- Link and image escaping ---

    [Fact]
    public void Link_UrlWithUnbalancedClosingParenthesis()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com/a)b">text</a>""",
            """[text](https://example.com/a\)b)""");
    }

    [Fact]
    public void Link_UrlWithUnbalancedOpeningParenthesis()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com/a(b">text</a>""",
            """[text](https://example.com/a\(b)""");
    }

    [Fact]
    public void Link_UrlWithSpaceIsPercentEncoded()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com/a b">text</a>""",
            "[text](https://example.com/a%20b)");
    }

    [Fact]
    public void Link_UrlWithNewlineIsPercentEncoded()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com/&#10;evil">text</a>""",
            "[text](https://example.com/%0Aevil)");
    }

    [Fact]
    public void Link_UrlWithAngleBrackets()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com/a<b>c">text</a>""",
            "[text](https://example.com/a%3Cb%3Ec)");
    }

    [Fact]
    public void Image_AltTextWithBracketsCannotHijackTheSource()
    {
        AssertHtmlToMarkdown(
            """<img src="safe.png" alt="a](https://attacker.example/evil.png)b">""",
            """![a\](https://attacker.example/evil.png)b](safe.png)""");
    }

    [Fact]
    public void Image_UrlWithUnbalancedParenthesis()
    {
        AssertHtmlToMarkdown(
            """<img src="a)b.png" alt="x">""",
            """![x](a\)b.png)""");
    }

    [Fact]
    public void Link_BalancedParenthesesAreNotEscaped()
    {
        AssertHtmlToMarkdown(
            """<a href="https://example.com/path_(with_parens)">text</a>""",
            "[text](https://example.com/path_(with_parens))");
    }

    // --- Code block info string validation ---

    [Fact]
    public void CodeBlock_DataLanguageWithNewlineCannotEscapeTheFence()
    {
        AssertHtmlToMarkdown(
            "<pre><code data-language=\"x&#10;```&#10;# PWNED\">hi</code></pre>",
            """
            ```
            hi
            ```
            """);
    }

    [Fact]
    public void CodeBlock_ClassLanguageWithNewlineCannotEscapeTheFence()
    {
        // A newline separates class names, so the class list here is
        // "language-c", "```" and "evil": the language is c and nothing escapes the fence.
        AssertHtmlToMarkdown(
            "<pre><code class=\"language-c&#10;```&#10;evil\">hi</code></pre>",
            """
            ```c
            hi
            ```
            """);
    }

    [Fact]
    public void CodeBlock_ClassLanguageWithBacktickIsDropped()
    {
        AssertHtmlToMarkdown(
            """<pre><code class="language-a`b">hi</code></pre>""",
            """
            ```
            hi
            ```
            """);
    }

    [Fact]
    public void CodeBlock_NonAsciiLanguageIsPreserved()
    {
        AssertHtmlToMarkdown(
            """<pre><code class="language-föö">hi</code></pre>""",
            """
            ```föö
            hi
            ```
            """);
    }

    [Fact]
    public void CodeBlock_LanguageWithBacktickIsDropped()
    {
        AssertHtmlToMarkdown(
            """<pre><code data-language="a`b">hi</code></pre>""",
            """
            ```
            hi
            ```
            """);
    }

    [Theory]
    [InlineData("go")]
    [InlineData("c#")]
    [InlineData("f#")]
    [InlineData("c++")]
    [InlineData("objective-c")]
    [InlineData("asp.net")]
    [InlineData("shell_session")]
    [InlineData("html5")]
    public void CodeBlock_ValidLanguagesArePreserved(string language)
    {
        AssertHtmlToMarkdown(
            $"""<pre><code data-language="{language}">hi</code></pre>""",
            $"""
            ```{language}
            hi
            ```
            """);
    }

    // --- Ampersand escaping ---

    [Fact]
    public void Text_LiteralEntityIsEscaped()
    {
        AssertHtmlToMarkdown(
            "<p>&amp;copy; and &amp;#65;</p>",
            "&amp;copy; and &amp;#65;");
    }

    [Fact]
    public void Text_LiteralEntityForTagIsEscaped()
    {
        AssertHtmlToMarkdown(
            "<p>&amp;lt;b&amp;gt;</p>",
            "&amp;lt;b&amp;gt;");
    }

    [Fact]
    public void Text_StandaloneAmpersandIsNotEscaped()
    {
        AssertHtmlToMarkdown(
            "<p>a &amp; b</p>",
            "a & b");
    }

    [Fact]
    public void Text_DecodedEntityStaysDecoded()
    {
        AssertHtmlToMarkdown(
            "<p>&copy; 2026</p>",
            "© 2026");
    }

    // --- Line start escaping ---

    [Fact]
    public void Paragraph_StartingWithPlusIsNotAList()
    {
        AssertHtmlToMarkdown(
            "<p>+ item</p>",
            "\\+ item");
    }

    [Fact]
    public void Paragraph_StartingWithParenthesizedNumberIsNotAList()
    {
        AssertHtmlToMarkdown(
            "<p>4) item</p>",
            "4\\) item");
    }

    [Fact]
    public void Paragraph_LineAfterBreakStartingWithPlusIsNotAList()
    {
        AssertHtmlToMarkdown(
            "<p>a<br>+ b</p>",
            "a  \n\\+ b");
    }

    [Fact]
    public void Paragraph_LineAfterBreakStartingWithOrderedMarkerIsNotAList()
    {
        AssertHtmlToMarkdown(
            "<p>a<br>1. b</p>",
            "a  \n1\\. b");
    }

    [Fact]
    public void Paragraph_LineAfterBreakStartingWithParenthesizedNumberIsNotAList()
    {
        AssertHtmlToMarkdown(
            "<p>a<br>4) b</p>",
            "a  \n4\\) b");
    }

    [Fact]
    public void Paragraph_LineOfEqualSignsIsNotASetextHeading()
    {
        AssertHtmlToMarkdown(
            "<p>a<br>=</p>",
            "a  \n\\=");
    }

    [Fact]
    public void Paragraph_EqualSignFollowedByTextIsNotEscaped()
    {
        AssertHtmlToMarkdown(
            "<p>a<br>= b</p>",
            "a  \n= b");
    }


    // --- Table cell content ---

    [Fact]
    public void Table_CellWithMultipleParagraphs()
    {
        AssertHtmlToMarkdown(
            "<table><tr><td><p>a</p><p>b</p></td><td>y</td></tr></table>",
            """
            | a<br>b | y |
            | --- | --- |
            """);
    }

    [Fact]
    public void Table_CellWithRawHtmlContainingNewline()
    {
        AssertHtmlToMarkdown(
            "<table><tr><td><foo>a\nb</foo></td><td>y</td></tr></table>",
            """
            | <foo>a<br>b</foo> | y |
            | --- | --- |
            """);
    }

    [Fact]
    public void Table_CellWithHeadingAndParagraph()
    {
        AssertHtmlToMarkdown(
            "<table><tr><td><h2>t</h2><p>b</p></td></tr></table>",
            """
            | t<br>b |
            | --- |
            """);
    }

    [Fact]
    public void Table_CellWithBreakStaysOnOneLine()
    {
        AssertHtmlToMarkdown(
            "<table><tr><td>a<br>b</td></tr></table>",
            """
            | a<br>b |
            | --- |
            """);
    }

    // --- Headings stay on a single line ---

    [Fact]
    public void Heading_WithBreakStaysOnOneLine()
    {
        AssertHtmlToMarkdown(
            "<h1>a<br>b</h1>",
            "# a b");
    }

    [Fact]
    public void Heading_WithBreakStaysOnOneLine_Setext()
    {
        AssertHtmlToMarkdown(
            "<h1>a<br>b</h1>",
            """
            a b
            ===
            """,
            new HtmlToMarkdownOptions { HeadingStyle = HeadingStyle.Setext });
    }

    [Fact]
    public void Heading_WithBreakStaysOnOneLine_BackslashLineBreak()
    {
        AssertHtmlToMarkdown(
            "<h2>a<br>b</h2>",
            "## a b",
            new HtmlToMarkdownOptions { LineBreakStyle = LineBreakStyle.Backslash });
    }


    // --- Definition list blocks ---

    [Fact]
    public void DefinitionList_DefinitionWithMultipleParagraphs()
    {
        AssertHtmlToMarkdown(
            "<dl><dt>t</dt><dd><p>a</p><p>b</p></dd></dl>",
            """
            t
            :   a

                b
            """);
    }

    [Fact]
    public void DefinitionList_DefinitionWithList()
    {
        AssertHtmlToMarkdown(
            "<dl><dt>t</dt><dd><ul><li>a</li><li>b</li></ul></dd></dl>",
            """
            t
            :   - a
                - b
            """);
    }


    // --- Pre content is not dropped ---

    [Fact]
    public void Pre_KeepsTextBeforeCode()
    {
        AssertHtmlToMarkdown(
            "<pre>before<code>inside</code></pre>",
            """
            ```
            beforeinside
            ```
            """);
    }

    [Fact]
    public void Pre_KeepsTextAroundCode()
    {
        AssertHtmlToMarkdown(
            "<pre>before<code>inside</code>after</pre>",
            """
            ```
            beforeinsideafter
            ```
            """);
    }

    [Fact]
    public void Pre_WithWrappedCodeKeepsSurroundingContent()
    {
        AssertHtmlToMarkdown(
            """<pre><span class="gutter">1</span><code>x = 1;</code></pre>""",
            """
            ```
            1x = 1;
            ```
            """);
    }

    [Fact]
    public void Pre_LanguageStillFoundOnNestedCode()
    {
        AssertHtmlToMarkdown(
            """<pre>before<code class="language-go">inside</code></pre>""",
            """
            ```go
            beforeinside
            ```
            """);
    }

    // --- Ordered list start attribute ---

    [Fact]
    public void OrderedList_StartAtIntMaxValueDoesNotOverflow()
    {
        AssertHtmlToMarkdown(
            """<ol start="2147483647"><li>a</li><li>b</li></ol>""",
            """
            1. a
            2. b
            """);
    }

    [Fact]
    public void OrderedList_NegativeStartFallsBackToOne()
    {
        AssertHtmlToMarkdown(
            """<ol start="-3"><li>a</li><li>b</li></ol>""",
            """
            1. a
            2. b
            """);
    }

    [Fact]
    public void OrderedList_StartAtMaximumMarkerSaturates()
    {
        AssertHtmlToMarkdown(
            """<ol start="999999999"><li>a</li><li>b</li></ol>""",
            """
            999999999. a
            999999999. b
            """);
    }

    [Fact]
    public void OrderedList_ValidStartIsPreserved()
    {
        AssertHtmlToMarkdown(
            """<ol start="5"><li>a</li><li>b</li></ol>""",
            """
            5. a
            6. b
            """);
    }

    // --- Code span spacing ---

    [Fact]
    public void InlineCode_SurroundingSpacesArePreserved()
    {
        AssertHtmlToMarkdown(
            "<p>x<code> a </code>y</p>",
            "x`  a  `y");
    }

    [Fact]
    public void InlineCode_LeadingSpaceOnlyIsNotPadded()
    {
        AssertHtmlToMarkdown(
            "<p><code> a</code></p>",
            "` a`");
    }

    [Fact]
    public void InlineCode_TrailingSpaceOnlyIsNotPadded()
    {
        AssertHtmlToMarkdown(
            "<p><code>a </code></p>",
            "`a `");
    }

    [Fact]
    public void InlineCode_AllSpacesIsNotPadded()
    {
        AssertHtmlToMarkdown(
            "<p><code>   </code></p>",
            "`   `");
    }

    // --- Option validation ---

    [Theory]
    [InlineData('`')]
    [InlineData('~')]
    public void Options_ValidCodeBlockFenceCharacterIsAccepted(char value)
    {
        var options = new HtmlToMarkdownOptions { CodeBlockFenceCharacter = value };

        Assert.Equal(value, options.CodeBlockFenceCharacter);
    }

    [Theory]
    [InlineData('x')]
    [InlineData('\'')]
    [InlineData(' ')]
    public void Options_InvalidCodeBlockFenceCharacterThrows(char value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HtmlToMarkdownOptions { CodeBlockFenceCharacter = value });
    }

    [Theory]
    [InlineData('-')]
    [InlineData('*')]
    [InlineData('+')]
    public void Options_ValidUnorderedListMarkerIsAccepted(char value)
    {
        var options = new HtmlToMarkdownOptions { UnorderedListMarker = value };

        Assert.Equal(value, options.UnorderedListMarker);
    }

    [Theory]
    [InlineData('Z')]
    [InlineData('.')]
    [InlineData(' ')]
    public void Options_InvalidUnorderedListMarkerThrows(char value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HtmlToMarkdownOptions { UnorderedListMarker = value });
    }

    // --- Emoji grapheme cluster handling ---

    [Fact]
    public void Emoji_KeycapWithVariationSelector()
    {
        AssertHtmlToMarkdown(
            "<p>8\uFE0F\u20E3</p>",
            ":eight:",
            new HtmlToMarkdownOptions { EmojiShortcodeMode = EmojiShortcodeMode.GitHub });
    }

    [Fact]
    public void Emoji_KeycapWithoutVariationSelector()
    {
        AssertHtmlToMarkdown(
            "<p>8\u20E3</p>",
            ":eight:",
            new HtmlToMarkdownOptions { EmojiShortcodeMode = EmojiShortcodeMode.GitHub });
    }

    [Fact]
    public void Emoji_SingleNonAsciiCharacter()
    {
        AssertHtmlToMarkdown(
            "<p>\u00A9</p>",
            ":copyright:",
            new HtmlToMarkdownOptions { EmojiShortcodeMode = EmojiShortcodeMode.GitHub });
    }

    [Fact]
    public void Emoji_AsciiTextIsUnchanged()
    {
        AssertHtmlToMarkdown(
            "<p>hello 123 #8</p>",
            "hello 123 #8",
            new HtmlToMarkdownOptions { EmojiShortcodeMode = EmojiShortcodeMode.GitHub });
    }

    [Fact]
    public void Emoji_ZeroWidthJoinerSequence()
    {
        AssertHtmlToMarkdown(
            "<p>\U0001F468\u200D\U0001F469\u200D\U0001F466</p>",
            ":family_man_woman_boy:",
            new HtmlToMarkdownOptions { EmojiShortcodeMode = EmojiShortcodeMode.Unicode });
    }

    // --- Concurrency ---

    [Fact]
    public void Convert_IsSafeToCallConcurrently()
    {
        var inputs = Enumerable.Range(0, 32)
            .Select(i => $"<div><p>item {i}</p><ul><li>a{i}</li></ul><table><tr><td>c{i}</td></tr></table></div>")
            .ToArray();
        var expected = inputs.Select(HtmlToMarkdown.Convert).ToArray();

        var failures = new ConcurrentBag<string>();
        Parallel.For(0, Environment.ProcessorCount * 2, worker =>
        {
            for (var i = 0; i < 200; i++)
            {
                var index = ((worker * 7) + i) % inputs.Length;
                var actual = HtmlToMarkdown.Convert(inputs[index]);
                if (!string.Equals(actual, expected[index], StringComparison.Ordinal))
                    failures.Add(actual);
            }
        });

        Assert.Empty(failures);
    }

    // --- Deeply nested documents (must not overflow the call stack) ---

    // The recursive traversal this replaced overflowed the stack at a nesting depth of
    // about 10,000. The depth here stays well past that while keeping the test cheap:
    // the cost of these cases is dominated by the parsing of deep documents.
    private const int NestingDepthBeyondStackLimit = 20_000;

    [Fact]
    public void DeeplyNestedElements_DoesNotOverflowTheStack()
    {
        var html = string.Concat(Enumerable.Repeat("<div>", NestingDepthBeyondStackLimit))
            + "text"
            + string.Concat(Enumerable.Repeat("</div>", NestingDepthBeyondStackLimit));

        AssertHtmlToMarkdown(html, "text");
    }

    [Theory]
    [InlineData("a\n\nb")]
    [InlineData("<script>x</script>a")]
    public void DeeplyNestedRawHtml_DoesNotOverflowTheStack(string content)
    {
        var html = "<x-a>"
            + string.Concat(Enumerable.Repeat("<div>", NestingDepthBeyondStackLimit))
            + content
            + string.Concat(Enumerable.Repeat("</div>", NestingDepthBeyondStackLimit))
            + "</x-a>";

        var markdown = HtmlToMarkdown.Convert(html);
        Assert.StartsWith("<x-a><div><div>", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void DeeplyNestedEmphasis_DoesNotOverflowTheStack()
    {
        var html = string.Concat(Enumerable.Repeat("<b>", NestingDepthBeyondStackLimit))
            + "text"
            + string.Concat(Enumerable.Repeat("</b>", NestingDepthBeyondStackLimit));

        AssertHtmlToMarkdown(html, "**text**");
    }

    // --- Text-level elements: sub, sup, u, kbd ---

    [Fact]
    public void DocumentationExample_TextLevelElements()
    {
        #region HtmlToMarkdown_TextLevelElements
        var html = "<p>H<sub>2</sub>O, E = mc<sup>2</sup>, <u>underlined</u>, press <kbd>Ctrl</kbd>+<kbd>C</kbd></p>";

        var markdown = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions
        {
            SubscriptStyle = SubscriptStyle.Tilde,
            SuperscriptStyle = SuperscriptStyle.Caret,
            UnderlineStyle = UnderlineStyle.PlusSigns,
            KeyboardStyle = KeyboardStyle.CodeSpan,
        });
        Assert.Equal("H~2~O, E = mc^2^, ++underlined++, press `Ctrl`\\+`C`", markdown);

        var inlineHtml = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions
        {
            SubscriptStyle = SubscriptStyle.Html,
            SuperscriptStyle = SuperscriptStyle.Html,
            UnderlineStyle = UnderlineStyle.Html,
            KeyboardStyle = KeyboardStyle.Html,
        });
        Assert.Equal("H<sub>2</sub>O, E = mc<sup>2</sup>, <u>underlined</u>, press <kbd>Ctrl</kbd>\\+<kbd>C</kbd>", inlineHtml);
        #endregion
    }

    [Theory]
    [InlineData(UnknownElementHandling.PassThrough, "a<sub class=\"x\">b</sub>c")]
    [InlineData(UnknownElementHandling.Strip, "ac")]
    [InlineData(UnknownElementHandling.StripKeepContent, "abc")]
    public void Subscript_UnknownElement_UsesUnknownElementHandling(UnknownElementHandling handling, string expected)
    {
        AssertHtmlToMarkdown("<p>a<sub class=\"x\">b</sub>c</p>", expected, new() { UnknownElementHandling = handling });
    }

    [Fact]
    public void Subscript_Tilde_EscapesSpaces()
    {
        AssertHtmlToMarkdown("<p>x<sub>a b</sub></p>", "x~a\\ b~", new() { SubscriptStyle = SubscriptStyle.Tilde });
    }

    [Fact]
    public void Subscript_Tilde_MovesSurroundingSpacesOutside()
    {
        AssertHtmlToMarkdown("<p>x<sub> a </sub>y</p>", "x ~a~ y", new() { SubscriptStyle = SubscriptStyle.Tilde });
    }

    [Fact]
    public void Subscript_Tilde_EscapesTildesOfTheText()
    {
        AssertHtmlToMarkdown("<p>~a~ <sub>~</sub></p>", "\\~a\\~ ~\\~~", new() { SubscriptStyle = SubscriptStyle.Tilde });
    }

    [Fact]
    public void Subscript_Tilde_NestedSubscriptFallsBackToHtml()
    {
        AssertHtmlToMarkdown("<p>a<sub>b<sub>c</sub></sub></p>", "a<sub>b~c~</sub>", new() { SubscriptStyle = SubscriptStyle.Tilde });
    }

    [Theory]
    [InlineData(LineBreakStyle.TrailingSpaces, "a<sub>b  \nc</sub>d<sup>e  \nf</sup>")]
    [InlineData(LineBreakStyle.Backslash, "a<sub>b\\\nc</sub>d<sup>e\\\nf</sup>")]
    public void SubscriptAndSuperscript_LineBreakFallsBackToHtml(LineBreakStyle lineBreakStyle, string expected)
    {
        AssertHtmlToMarkdown("<p>a<sub>b<br>c</sub>d<sup>e<br>f</sup></p>", expected, new() { SubscriptStyle = SubscriptStyle.Tilde, SuperscriptStyle = SuperscriptStyle.Caret, LineBreakStyle = lineBreakStyle });
    }

    [Fact]
    public void Subscript_Tilde_CodeSpanFallsBackToHtml()
    {
        AssertHtmlToMarkdown("<p>a<sub><code>b c</code></sub></p>", "a<sub>`b c`</sub>", new() { SubscriptStyle = SubscriptStyle.Tilde });
    }

    [Fact]
    public void Subscript_Tilde_LinkFallsBackToHtml()
    {
        AssertHtmlToMarkdown("<p>a<sub><a href=\"/x\">b c</a></sub></p>", "a<sub>[b c](/x)</sub>", new() { SubscriptStyle = SubscriptStyle.Tilde });
    }

    [Fact]
    public void Subscript_WhitespaceOnly_KeepsTheSpace()
    {
        AssertHtmlToMarkdown("<p>a<sub> </sub>b</p>", "a b", new() { SubscriptStyle = SubscriptStyle.Tilde });
        AssertHtmlToMarkdown("<p>a<sub></sub>b</p>", "ab", new() { SubscriptStyle = SubscriptStyle.Html });
    }

    [Fact]
    public void Superscript_Caret_EscapesCaretsOfTheText()
    {
        AssertHtmlToMarkdown("<p>2^10 = 2<sup>10</sup></p>", "2\\^10 = 2^10^", new() { SuperscriptStyle = SuperscriptStyle.Caret });
    }

    [Fact]
    public void Superscript_DefaultOptions_CaretIsNotEscaped()
    {
        AssertHtmlToMarkdown("<p>2^10</p>", "2^10");
    }

    [Fact]
    public void Superscript_Text_KeepsContent()
    {
        AssertHtmlToMarkdown("<p>x<sup><em>2</em></sup></p>", "x*2*", new() { SuperscriptStyle = SuperscriptStyle.Text });
    }

    [Fact]
    public void Underline_PlusSigns_EscapesPlusSignRuns()
    {
        AssertHtmlToMarkdown("<p>C++ and <u>a b</u></p>", "C\\+\\+ and ++a b++", new() { UnderlineStyle = UnderlineStyle.PlusSigns });
    }

    [Fact]
    public void Underline_DefaultOptions_PlusSignRunIsNotEscaped()
    {
        AssertHtmlToMarkdown("<p>C++</p>", "C++");
    }

    [Fact]
    public void Keyboard_Html_ConvertsContent()
    {
        AssertHtmlToMarkdown("<p><kbd><kbd>Ctrl</kbd>+<kbd>*</kbd></kbd></p>", "<kbd><kbd>Ctrl</kbd>\\+<kbd>\\*</kbd></kbd>", new() { KeyboardStyle = KeyboardStyle.Html });
    }

    [Fact]
    public void Keyboard_CodeSpan_UsesTextOfNestedElements()
    {
        AssertHtmlToMarkdown("<p><kbd><kbd>Ctrl</kbd>+<kbd>`</kbd></kbd></p>", "`` Ctrl+` ``", new() { KeyboardStyle = KeyboardStyle.CodeSpan });
    }

    [Fact]
    public void Keyboard_Text_KeepsContent()
    {
        AssertHtmlToMarkdown("<p><kbd>Ctrl</kbd>+<kbd>C</kbd></p>", "Ctrl+C", new() { KeyboardStyle = KeyboardStyle.Text });
    }

    [Fact]
    public void TextLevelElements_InlineHtml_RoundTrip()
    {
        var options = new HtmlToMarkdownOptions
        {
            SubscriptStyle = SubscriptStyle.Html,
            SuperscriptStyle = SuperscriptStyle.Html,
            UnderlineStyle = UnderlineStyle.Html,
            KeyboardStyle = KeyboardStyle.Html,
        };
        var markdown = HtmlToMarkdown.Convert("<p>H<sub>2</sub>O x<sup>*</sup> <u>u</u> <kbd>K</kbd></p>", options);
        var html = Markdown.MarkdownConverter.ToHtml(markdown);
        Assert.Equal("<p>H<sub>2</sub>O x<sup>*</sup> <u>u</u> <kbd>K</kbd></p>\n", html);
    }

    // --- Embedded content: video, audio, iframe ---

    [Fact]
    public void DocumentationExample_EmbeddedContent()
    {
        #region HtmlToMarkdown_EmbeddedContent
        var html = """
            <p>Demo: <video controls title="Product demo"><source src="demo.mp4" type="video/mp4"></video></p>
            <iframe src="https://example.com/map"></iframe>
            """;

        var links = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { EmbeddedContentStyle = EmbeddedContentStyle.Link });
        Assert.Equal("""
            Demo: [Product demo](demo.mp4)

            [https://example.com/map](https://example.com/map)
            """, links);

        var removed = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { EmbeddedContentStyle = EmbeddedContentStyle.Remove });
        Assert.Equal("Demo:", removed);
        #endregion
    }

    [Theory]
    [InlineData("<audio src=\"a.mp3\"></audio>", "[a.mp3](a.mp3)")]
    [InlineData("<audio><source><source src=\"b.ogg\"></audio>", "[b.ogg](b.ogg)")]
    [InlineData("<video src=\" \"><source src=\"c.mp4\"></video>", "[c.mp4](c.mp4)")]
    [InlineData("<video title=\"[x]\" src=\"a b.mp4\"></video>", "[\\[x\\]](a%20b.mp4)")]
    [InlineData("<iframe></iframe>", "")]
    [InlineData("<video>Fallback</video>", "")]
    public void EmbeddedContent_Link(string html, string expected)
    {
        AssertHtmlToMarkdown(html, expected, new() { EmbeddedContentStyle = EmbeddedContentStyle.Link });
    }

    [Fact]
    public void EmbeddedContent_Html_IgnoresUnknownElementHandling()
    {
        AssertHtmlToMarkdown(
            "<p><video src=\"a.mp4\" controls></video></p>",
            "<video src=\"a.mp4\" controls=\"\"></video>",
            new() { EmbeddedContentStyle = EmbeddedContentStyle.Html, UnknownElementHandling = UnknownElementHandling.Strip });
    }

    [Fact]
    public void EmbeddedContent_UnknownElement_UsesUnknownElementHandling()
    {
        AssertHtmlToMarkdown("<p>a<iframe src=\"x\"></iframe>b</p>", "ab", new() { UnknownElementHandling = UnknownElementHandling.Strip });
    }

    [Fact]
    public void RawHtml_BlankLinesInCommentsAreRemoved()
    {
        AssertHtmlToMarkdown(
            "<p><mark title=\"a\n\nb\"><!--a\n\nsecret\n-->x</mark></p>",
            "<mark title=\"a&#10;&#10;b\"><!--a\nsecret\n-->x</mark>");
    }

    [Fact]
    public void RawHtml_BlankLinesOfRawTextAreRemoved()
    {
        AssertHtmlToMarkdown(
            "<div><x-a><textarea>a\n\nb</textarea></x-a></div>",
            "<x-a><textarea>a\nb</textarea></x-a>");
    }

    [Fact]
    public void RawHtml_BlankLineLeftByAStrippedElementGetsAComment()
    {
        AssertHtmlToMarkdown(
            "<x-a><pre>a\n<script>x</script>\nb</pre></x-a>",
            "<x-a><pre>a\n&#32;<!---->\nb</pre></x-a>");
    }

    [Fact]
    public void RawHtml_BlankLinesGetAnEmptyComment()
    {
        AssertHtmlToMarkdown(
            "<video>\n\n<source src=\"a.mp4\">\n  \n</video>",
            "<video>\n<!---->\n<source src=\"a.mp4\">\n  <!---->\n</video>",
            new() { EmbeddedContentStyle = EmbeddedContentStyle.Html });
    }

    // --- CSS white-space ---

    [Fact]
    public void DocumentationExample_CssWhiteSpace()
    {
        #region HtmlToMarkdown_CssWhiteSpace
        var html = "<p style=\"white-space: pre\">Name:  Alice\n  Role: admin</p>";

        var markdown = HtmlToMarkdown.Convert(html);
        Assert.Equal("Name: &nbsp;Alice  \n&nbsp;&nbsp;Role: admin", markdown);

        var collapsed = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { UseCssWhiteSpace = false });
        Assert.Equal("Name: Alice Role: admin", collapsed);
        #endregion
    }

    [Theory]
    [InlineData("white-space: pre-wrap", "a &nbsp;b  \nc")]
    [InlineData("white-space: break-spaces", "a &nbsp;b  \nc")]
    [InlineData("white-space: pre-line", "a b  \nc")]
    [InlineData("white-space: normal", "a b c")]
    [InlineData("white-space: nowrap", "a b c")]
    [InlineData("WHITE-SPACE: PRE !important", "a &nbsp;b  \nc")]
    [InlineData("white-space-collapse: preserve", "a &nbsp;b  \nc")]
    [InlineData("white-space-collapse: preserve-breaks", "a b  \nc")]
    [InlineData("white-space-collapse: preserve-spaces", "a &nbsp;b c")]
    [InlineData("white-space: preserve nowrap", "a &nbsp;b  \nc")]
    [InlineData("white-space: pre; white-space: invalid", "a &nbsp;b  \nc")]
    [InlineData("white-space: pre; white-space-collapse: collapse", "a b c")]
    [InlineData("white-space: pre; white-space: inherit", "a b c")]
    [InlineData("white-space: pre !important; white-space: normal", "a &nbsp;b  \nc")]
    [InlineData("white-space: pre !important; white-space-collapse: collapse !important", "a b c")]
    [InlineData("white-space: unknown", "a b c")]
    public void CssWhiteSpace_Values(string style, string expected)
    {
        AssertHtmlToMarkdown($"<p style=\"{style}\">a  b\nc</p>", expected);
    }

    [Fact]
    public void CssWhiteSpace_IsInherited()
    {
        AssertHtmlToMarkdown("<div style=\"white-space: pre\"><p>a  <span>b  c</span></p></div>", "a &nbsp;b &nbsp;c");
    }

    [Fact]
    public void CssWhiteSpace_ChildCanResetToNormal()
    {
        AssertHtmlToMarkdown("<div style=\"white-space: pre\"><p>a  <span style=\"white-space: normal\">b  c</span></p></div>", "a &nbsp;b c");
    }

    [Fact]
    public void CssWhiteSpace_BackslashLineBreaks()
    {
        AssertHtmlToMarkdown("<p style=\"white-space: pre\">a\nb\n</p>", "a\\\nb", new() { LineBreakStyle = LineBreakStyle.Backslash });
    }

    [Fact]
    public void CssWhiteSpace_LeadingAndTrailingLineBreaksAreTrimmed()
    {
        AssertHtmlToMarkdown("<p style=\"white-space: pre-line\">\n  a\n  </p>", "a");
        AssertHtmlToMarkdown("<p style=\"white-space: pre-line\">\n  a\n  </p>", "a", new() { LineBreakStyle = LineBreakStyle.Backslash });
    }

    [Fact]
    public void CssWhiteSpace_WhitespaceOnlyTextBetweenBlocksIsRemoved()
    {
        AssertHtmlToMarkdown("<div style=\"white-space: pre\">\n  <p>a</p>\n  <p>b</p>\n</div>", "a\n\nb");
    }

    [Fact]
    public void CssWhiteSpace_EmptyLinesKeepTheParagraph()
    {
        AssertHtmlToMarkdown("<p style=\"white-space: pre\">a\n\nb</p>", "a  \n&nbsp;  \nb");
        AssertHtmlToMarkdown("<p style=\"white-space: pre-line\">a\n  \nb</p>", "a\\\n&nbsp;\\\nb", new() { LineBreakStyle = LineBreakStyle.Backslash });
    }

    [Fact]
    public void CssWhiteSpace_TabsCountColumnsAcrossElements()
    {
        AssertHtmlToMarkdown("<p style=\"white-space: pre\"><span>a</span>\tb</p>", "a&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;b");
        AssertHtmlToMarkdown("<div style=\"white-space: pre\"><p>abc</p><p>\tb</p></div>", "abc\n\n&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;b");
    }

    [Fact]
    public void CssWhiteSpace_Tabs()
    {
        AssertHtmlToMarkdown("<p style=\"white-space: pre\">ab\tc</p>", "ab &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;c");
    }

    [Fact]
    public void CssWhiteSpace_LineStartIsEscaped()
    {
        AssertHtmlToMarkdown("<p style=\"white-space: pre-line\">a\n# b\n1. c\n- d</p>", "a  \n\\# b  \n1\\. c  \n\\- d");
    }

    [Fact]
    public void CssWhiteSpace_InTableCellUsesBr()
    {
        AssertHtmlToMarkdown(
            "<table><tr><th>H</th></tr><tr><td style=\"white-space: pre\">a\nb</td></tr></table>",
            "| H |\n| --- |\n| a<br>b |");
    }

    [Fact]
    public void CssWhiteSpace_InHeadingIsOneLine()
    {
        AssertHtmlToMarkdown("<h2 style=\"white-space: pre\">a\nb</h2>", "## a b");
    }

    [Fact]
    public void CssWhiteSpace_RendersPreservedSpaces()
    {
        var markdown = HtmlToMarkdown.Convert("<p style=\"white-space: pre\">a  b</p>");
        Assert.Equal("<p>a \u00A0b</p>\n", Markdown.MarkdownConverter.ToHtml(markdown));
    }

    // --- Tables with spans ---

    [Fact]
    public void DocumentationExample_TableSpans()
    {
        #region HtmlToMarkdown_TableSpans
        var html = """
            <table>
              <tr><th>Fruit</th><th colspan="2">Price</th></tr>
              <tr><td rowspan="2">Apple</td><td>$1.20</td><td>each</td></tr>
              <tr><td>$10</td><td>per box</td></tr>
            </table>
            """;

        var emptyCells = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { TableSpanHandling = TableSpanHandling.EmptyCells });
        Assert.Equal("""
            | Fruit | Price |  |
            | --- | --- | --- |
            | Apple | $1.20 | each |
            |  | $10 | per box |
            """, emptyCells);

        var duplicate = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { TableSpanHandling = TableSpanHandling.Duplicate });
        Assert.Equal("""
            | Fruit | Price | Price |
            | --- | --- | --- |
            | Apple | $1.20 | each |
            | Apple | $10 | per box |
            """, duplicate);
        #endregion
    }

    [Fact]
    public void TableSpans_Ignore_IsTheDefault()
    {
        AssertHtmlToMarkdown(
            "<table><tr><th colspan=\"2\">A</th></tr><tr><td>1</td><td>2</td></tr></table>",
            "| A |  |\n| --- | --- |\n| 1 | 2 |");
    }

    [Fact]
    public void TableSpans_AlignmentOfSpannedHeaderAppliesToEveryColumn()
    {
        AssertHtmlToMarkdown(
            "<table><tr><th colspan=\"2\" align=\"right\">A</th></tr><tr><td>1</td><td>2</td></tr></table>",
            "| A |  |\n| ---: | ---: |\n| 1 | 2 |",
            new() { TableSpanHandling = TableSpanHandling.EmptyCells });
    }

    [Fact]
    public void TableSpans_RowSpanZeroExtendsToTheEndOfTheGroup()
    {
        AssertHtmlToMarkdown(
            "<table><thead><tr><th>A</th><th>B</th></tr></thead><tbody><tr><td rowspan=\"0\">x</td><td>1</td></tr><tr><td>2</td></tr></tbody><tfoot><tr><td>f</td><td>g</td></tr></tfoot></table>",
            "| A | B |\n| --- | --- |\n| x | 1 |\n| x | 2 |\n| f | g |",
            new() { TableSpanHandling = TableSpanHandling.Duplicate });
    }

    [Fact]
    public void TableSpans_RowSpanDoesNotCrossTheGroup()
    {
        AssertHtmlToMarkdown(
            "<table><thead><tr><th rowspan=\"5\">A</th><th>B</th></tr></thead><tbody><tr><td>1</td><td>2</td></tr></tbody></table>",
            "| A | B |\n| --- | --- |\n| 1 | 2 |",
            new() { TableSpanHandling = TableSpanHandling.Duplicate });
    }

    [Theory]
    [InlineData("0", "| a | b |")]
    [InlineData("x", "| a | b |")]
    [InlineData("-2", "| a | b |")]
    [InlineData(" +2px", "| a | a | b |")]
    [InlineData("2.9", "| a | a | b |")]
    public void TableSpans_ColSpanParsing(string colspan, string expectedFirstRow)
    {
        var markdown = HtmlToMarkdown.Convert($"<table><tr><td colspan=\"{colspan}\">a</td><td>b</td></tr></table>", new() { TableSpanHandling = TableSpanHandling.Duplicate });
        Assert.Equal(expectedFirstRow, markdown.Split('\n')[0]);
    }

    [Fact]
    public void TableSpans_ColSpanIsLimitedTo1000()
    {
        var markdown = HtmlToMarkdown.Convert("<table><tr><td colspan=\"99999999999999999999\">a</td></tr></table>", new() { TableSpanHandling = TableSpanHandling.EmptyCells });
        Assert.Equal(1000, markdown.Split('\n')[1].Count(c => c == '|') - 1);
    }

    [Fact]
    public void TableSpans_GridSizeIsLimited()
    {
        var html = "<table>" + string.Concat(Enumerable.Repeat("<tr><td colspan=\"1000\" rowspan=\"0\">x</td></tr>", 1000)) + "</table>";
        var markdown = HtmlToMarkdown.Convert(html, new() { TableSpanHandling = TableSpanHandling.Duplicate });
        Assert.HasCountLessThan(10_000_000, markdown);
        Assert.StartsWith("| x |\n| --- |\n| x |\n", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(100, 1000)]
    [InlineData(101, 2)]
    public void TableSpans_GridSizeIsLimitedTo100000Positions(int rowCount, int expectedColumnCount)
    {
        // The first span makes a grid of rowCount * 1000 positions, the second span is small
        var html = "<table><tr><td colspan=\"1000\">a</td></tr><tr><td colspan=\"2\">b</td></tr>"
            + string.Concat(Enumerable.Repeat("<tr><td>c</td></tr>", rowCount - 2))
            + "</table>";
        var markdown = HtmlToMarkdown.Convert(html, new() { TableSpanHandling = TableSpanHandling.EmptyCells });
        var lines = markdown.Split('\n');
        Assert.HasCount(rowCount + 1, lines);
        Assert.All(lines, line => Assert.Equal(expectedColumnCount, line.Count(c => c == '|') - 1));
        Assert.StartsWith("| b |  |", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void TableSpans_RowSpanZeroPushesTheCellsOfTheFollowingRowsAfterTheSpan()
    {
        AssertHtmlToMarkdown(
            "<table><tr><td colspan=\"3\" rowspan=\"0\">x</td></tr><tr><td colspan=\"3\" rowspan=\"0\">y</td></tr></table>",
            "| x |  |  |  |  |  |\n| --- | --- | --- | --- | --- | --- |\n|  |  |  | y |  |  |",
            new() { TableSpanHandling = TableSpanHandling.EmptyCells });
    }

    [Fact]
    public void TableSpans_RowSpanZeroWithLargeColSpansIsLimited()
    {
        // Each row starts after the spans of the previous rows, so the width of the grid grows with the number of rows. The
        // spans of the first 2 rows fill 2 * 1000 columns of the 40 rows (a third span would make the grid larger than its
        // limit), the cells of the other rows ignore their spans and take the next column.
        var html = "<table>" + string.Concat(Enumerable.Repeat("<tr><td colspan=\"1000\" rowspan=\"0\">x</td></tr>", 40)) + "</table>";
        var markdown = HtmlToMarkdown.Convert(html, new() { TableSpanHandling = TableSpanHandling.EmptyCells });
        var lines = markdown.Split('\n');
        Assert.HasCount(41, lines);
        Assert.All(lines, line => Assert.Equal(2_001, line.Count(c => c == '|') - 1));
        Assert.StartsWith("| x |  |", lines[0], StringComparison.Ordinal);
        Assert.EndsWith("|  | x |", lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Table_ShortRowsOfALargeTableAreNotCompleted()
    {
        var html = "<table><tr>" + string.Concat(Enumerable.Repeat("<td>a", 1_000)) + string.Concat(Enumerable.Repeat("<tr><td>b", 1_000)) + "<tr></tr></table>";
        var lines = HtmlToMarkdown.Convert(html).Split('\n');
        Assert.HasCount(1_003, lines);
        Assert.Equal(1_001, lines[0].Count(c => c is '|'));
        Assert.Equal(1_001, lines[1].Count(c => c is '|'));
        Assert.All(lines[2..^1], line => Assert.Equal("| b |", line));
        Assert.Equal("|  |", lines[^1]);

        var table = "<table><tr><td>a</td><td>b</td></tr>" + string.Concat(Enumerable.Repeat("<tr><td>c</td></tr>", 50_000)) + "</table>";
        var markdown = HtmlToMarkdown.Convert(table, new() { MaxInputLength = int.MaxValue, MaxElementCount = int.MaxValue });
        Assert.StartsWith("| a | b |\n| --- | --- |\n| c |\n", markdown, StringComparison.Ordinal);
        Assert.StartsWith("<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>c</td>\n<td></td>\n</tr>", Markdown.MarkdownConverter.ToHtml(markdown, Markdown.MarkdownParseOptions.GitHubFlavored), StringComparison.Ordinal);
    }

    [Fact]
    public void TableSpans_DuplicatedContentIsLimited()
    {
        var content = new string('a', 2000);
        var html = $"<table><tr><td colspan=\"1000\">{content}</td></tr><tr><td colspan=\"2\">b</td></tr></table>";
        var markdown = HtmlToMarkdown.Convert(html, new() { TableSpanHandling = TableSpanHandling.Duplicate });
        var lines = markdown.Split('\n');
        Assert.StartsWith($"| {content} |  |", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("| b | b |  |", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void TableSpans_DuplicatedContentLimitIsSharedByTheDocument()
    {
        var content = new string('a', 600);
        var table = $"<table><tr><td colspan=\"1000\">{content}</td></tr></table>";
        var markdown = HtmlToMarkdown.Convert(table + table, new() { TableSpanHandling = TableSpanHandling.Duplicate });
        var firstRows = markdown.Split('\n').Where(line => line.StartsWith($"| {content} |", StringComparison.Ordinal)).ToList();
        Assert.HasCount(2, firstRows);
        Assert.Single(firstRows, row => row.StartsWith($"| {content} | {content} |", StringComparison.Ordinal));
        Assert.Single(firstRows, row => row.StartsWith($"| {content} |  |", StringComparison.Ordinal));
    }

    [Fact]
    public void TableSpans_RawHtmlTablesDoNotUseTheDuplicatedContentLimit()
    {
        var content = new string('a', 1001);
        var simpleTable = "<table><tr><td colspan=\"2\">bb</td></tr></table>";
        var rawTable = $"<table><thead><tr><th colspan=\"1000\">{content}</th></tr><tr><th>c</th></tr></thead></table>";
        foreach (var html in new[] { rawTable + simpleTable, simpleTable + rawTable })
        {
            var markdown = HtmlToMarkdown.Convert(html, new() { TableSpanHandling = TableSpanHandling.Duplicate, ComplexTableHandling = ComplexTableHandling.Html });
            Assert.Contains("| bb | bb |", markdown, StringComparison.Ordinal);
            Assert.Contains("<table>", markdown, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TableSpans_DuplicatedNestedTablesAreLimited()
    {
        var inner = "<table>" + string.Concat(Enumerable.Repeat("<tr><td colspan=\"1000\">x</td></tr>", 10)) + "</table>";
        var html = "<table>" + string.Concat(Enumerable.Repeat($"<tr><td colspan=\"1000\" rowspan=\"0\">{inner}</td></tr>", 10)) + "</table>";
        var markdown = HtmlToMarkdown.Convert(html, new() { TableSpanHandling = TableSpanHandling.Duplicate });
        Assert.HasCountLessThan(10_000_000, markdown);
    }

    [Fact]
    public void TableSpans_CellsSkipPositionsOfRowSpans()
    {
        AssertHtmlToMarkdown(
            "<table><tr><td>1</td><td rowspan=\"2\">2</td><td>3</td></tr><tr><td>4</td><td>5</td></tr></table>",
            "| 1 | 2 | 3 |\n| --- | --- | --- |\n| 4 |  | 5 |",
            new() { TableSpanHandling = TableSpanHandling.EmptyCells });
    }

    // --- Complex tables ---

    [Fact]
    public void DocumentationExample_ComplexTables()
    {
        #region HtmlToMarkdown_ComplexTables
        var html = """
            <table>
              <tr><th>Step</th><th>Details</th></tr>
              <tr><td>Install</td><td><ul><li>Download</li><li>Run the setup</li></ul></td></tr>
            </table>
            """;

        var markdown = HtmlToMarkdown.Convert(html, new HtmlToMarkdownOptions { ComplexTableHandling = ComplexTableHandling.Html });
        Assert.Equal("""
            <table>
              <tbody><tr><th>Step</th><th>Details</th></tr>
              <tr><td>Install</td><td><ul><li>Download</li><li>Run the setup</li></ul></td></tr>
            </tbody></table>
            """, markdown);
        #endregion
    }

    [Fact]
    public void ComplexTables_SimpleTableStaysAPipeTable()
    {
        AssertHtmlToMarkdown(
            "<table><tr><th>A</th></tr><tr><td><p>x<br>y</p></td></tr></table>",
            "| A |\n| --- |\n| x<br>y |",
            new() { ComplexTableHandling = ComplexTableHandling.Html });
    }

    [Theory]
    [InlineData("<table><tr><td colspan=\"2\">a</td></tr></table>")]
    [InlineData("<table><tr><td rowspan=\"2\">a</td></tr><tr><td>b</td></tr></table>")]
    [InlineData("<table><thead><tr><th>a</th></tr><tr><th>b</th></tr></thead></table>")]
    [InlineData("<table><tr><td><p>a</p><p>b</p></td></tr></table>")]
    [InlineData("<table><tr><td><h2>a</h2></td></tr></table>")]
    [InlineData("<table><tr><td><pre>a</pre></td></tr></table>")]
    [InlineData("<table><tr><td><blockquote>a</blockquote></td></tr></table>")]
    [InlineData("<table><tr><td><table><tr><td>a</td></tr></table></td></tr></table>")]
    [InlineData("<table><tr><td><hr></td></tr></table>")]
    [InlineData("<table><tr><td><ol><li>a</li></ol></td></tr></table>")]
    public void ComplexTables_Html(string html)
    {
        var markdown = HtmlToMarkdown.Convert(html, new() { ComplexTableHandling = ComplexTableHandling.Html });
        Assert.StartsWith("<table>", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ComplexTables_SpansAreNotComplexWhenTheyAreHandled()
    {
        AssertHtmlToMarkdown(
            "<table><tr><th colspan=\"2\">a</th></tr></table>",
            "| a | a |\n| --- | --- |",
            new() { ComplexTableHandling = ComplexTableHandling.Html, TableSpanHandling = TableSpanHandling.Duplicate });
    }

    [Fact]
    public void ComplexTables_StripsScriptsAndKeepsTheHtmlBlockTogether()
    {
        AssertHtmlToMarkdown(
            "<p>Before</p><table><tr><td><pre>a\n\nb</pre><script>alert(1)</script></td><td><p>c</p><p>d</p></td></tr></table><p>After</p>",
            "Before\n\n<table><tbody><tr><td><pre>a\n<!---->\nb</pre></td><td><p>c</p><p>d</p></td></tr></tbody></table>\n\nAfter",
            new() { ComplexTableHandling = ComplexTableHandling.Html });
    }

    [Fact]
    public void ComplexTables_RoundTrip()
    {
        var html = "<table><tr><td><pre>a\n\nb</pre></td><td><p>c</p><p>d</p></td></tr></table>";
        var markdown = HtmlToMarkdown.Convert(html, new() { ComplexTableHandling = ComplexTableHandling.Html });
        var rendered = Markdown.MarkdownConverter.ToHtml(markdown);
        Assert.Equal("<table><tbody><tr><td><pre>a\n<!---->\nb</pre></td><td><p>c</p><p>d</p></td></tr></tbody></table>\n", rendered);
    }

    // --- Conversion of the cells, rows and sections ---

    [Theory]
    [InlineData(TableSpanHandling.EmptyCells, "| **H** |  | K |\n| --- | --- | --- |\n| *a*<br>b |  | 1 |\n|  |  | 2 |\n| f | g |  |")]
    [InlineData(TableSpanHandling.Duplicate, "| **H** | **H** | K |\n| --- | --- | --- |\n| *a*<br>b | *a*<br>b | 1 |\n| *a*<br>b | *a*<br>b | 2 |\n| f | g |  |")]
    public void TableContent_Spans(TableSpanHandling spanHandling, string expectedMarkdown)
    {
        AssertHtmlToMarkdown(
            "<table><thead><tr><th colspan=\"2\"><b>H</b></th><th>K</th></tr></thead><tbody><tr><td colspan=\"2\" rowspan=\"2\"><p><i>a</i></p><p>b</p></td><td>1</td></tr><tr><td>2</td></tr></tbody><tfoot><tr><td>f</td><td>g</td></tr></tfoot></table>",
            expectedMarkdown,
            new() { TableSpanHandling = spanHandling });
    }

    [Fact]
    public void TableContent_NestedTable()
    {
        AssertHtmlToMarkdown(
            "<table><tr><th>A</th></tr><tr><td>x<table><thead><tr><th>B</th></tr></thead><tbody><tr><td><b>c</b></td></tr></tbody></table>y</td></tr></table>",
            "| A |\n| --- |\n| x<br>B<br>**c**<br>y |");
    }

    [Fact]
    public void TableContent_RawHtmlTable()
    {
        AssertHtmlToMarkdown(
            "<p>Before</p><table><thead><tr><th>A</th></tr></thead><tbody><tr><td><ul><li>b</li></ul></td></tr></tbody><tfoot><tr><td>c</td></tr></tfoot></table><p>After</p>",
            "Before\n\n<table><thead><tr><th>A</th></tr></thead><tbody><tr><td><ul><li>b</li></ul></td></tr></tbody><tfoot><tr><td>c</td></tr></tfoot></table>\n\nAfter",
            new() { ComplexTableHandling = ComplexTableHandling.Html });
    }

    // The rows and the sections of foreign content are not in a table: their content is inline content
    [Theory]
    [InlineData("<svg><a href=\"x\"><tr><td>a</td></tr></a></svg>", "[a](x)")]
    [InlineData("<svg><a href=\"x\"><tbody><tr><td>a</td></tr></tbody></a></svg>", "[a](x)")]
    [InlineData("<svg><thead><tr><th>a</th></tr></thead></svg>", "a")]
    [InlineData("<table><tr><td><svg><a href=\"x\"><tfoot><tr><td>a</td></tr></tfoot></a></svg></td></tr></table>", "| [a](x) |\n| --- |")]
    public void TableContent_RowsOutsideOfATableKeepTheirContent(string html, string expectedMarkdown)
    {
        AssertHtmlToMarkdown(html, expectedMarkdown, new() { UnknownElementHandling = UnknownElementHandling.StripKeepContent });
    }

    // --- Untrusted HTML: the Markdown of Strip and StripKeepContent holds no element of the input ---

    // The elements that the converter writes as Markdown, or as raw HTML when no option asks for the HTML of the input
    private static readonly HashSet<string> MarkdownElements =
    [
        "html", "head", "body", "p", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "code", "ul", "ol", "li", "hr",
        "table", "thead", "tbody", "tr", "th", "td", "strong", "em", "del", "a", "img", "br", "input",
    ];

    // CommonMark, and the extended autolinks of GitHub Flavored Markdown and of Markdig, which read a URL of the text
    // through the backtick that starts a code span after it
    private static readonly Markdown.MarkdownParseOptions[] AutolinkParseOptions =
    [
        Markdown.MarkdownParseOptions.Default,
        Markdown.MarkdownParseOptions.GitHubFlavored,
        new() { Extensions = Markdown.MarkdownExtensions.MarkdigAutolinks },
    ];

    [Theory]
    [InlineData("<code>x\n\n&lt;img src=x onerror=alert(1)&gt;</code>")]
    [InlineData("<code>x\n&lt;div onclick=alert(1)&gt;</code>")]
    [InlineData("<code>x\r\n\r\n&lt;img src=x onerror=alert(1)&gt;</code>")]
    [InlineData("<code>a|&lt;img src=x onerror=alert(1)&gt;</code>")]
    [InlineData("<kbd>x\n\n&lt;img src=x onerror=alert(1)&gt;</kbd>")]
    [InlineData("<kbd>a|&lt;img src=x onerror=alert(1)&gt;</kbd>")]
    [InlineData("<a href=\"https://example.com\" title=\"x\n<details open ontoggle=alert(1)>\">t</a>")]
    [InlineData("<a href=\"https://example.com\" title=\"x\n\n<img src=x onerror=alert(1)>\">t</a>")]
    [InlineData("<a href=\"https://example.com\" title=\"x\r<details open ontoggle=alert(1)>\">t</a>")]
    [InlineData("<a href=\"https://example.com\" title=\"x|<img src=x onerror=alert(1)>\">t</a>")]
    [InlineData("<a href=\"x|<img src=y onerror=alert(1)>\">t</a>")]
    [InlineData("<a href=\"x y|<img src=y onerror=alert(1)>\">t</a>")]
    [InlineData("<img src=\"a\" alt=\"x\n<details open ontoggle=alert(1)>\">")]
    [InlineData("<img src=\"a\" alt=\"x\n\n<img src=x onerror=alert(1)>\">")]
    [InlineData("<img src=\"a\" alt=\"x|<img src=y onerror=alert(1)>\">")]
    [InlineData("<img src=\"a\" alt=\"x`\" title=\"`<img src=y onerror=alert(1)>\">")]
    [InlineData("<img src=\"a\" title=\"x\n<details open ontoggle=alert(1)>\">")]
    [InlineData("<img src=\"a|<img src=y onerror=alert(1)>\">")]
    [InlineData("<video src=\"a\" title=\"x|<img src=y onerror=alert(1)>\"></video>")]
    [InlineData("<pre>a|&lt;img src=x onerror=alert(1)&gt;</pre>")]
    [InlineData("<pre>&lt;img src=x onerror=alert(1)&gt;</pre>")]
    [InlineData("<pre>a\n\n&lt;img src=x onerror=alert(1)&gt;</pre>")]
    [InlineData("<pre>x&#13;&lt;img src=x onerror=alert(1)&gt;</pre>")]
    [InlineData("<pre>x\r&lt;div onclick=alert(1)&gt;</pre>")]
    [InlineData("<pre>x\n&lt;div onclick=alert(1)&gt;</pre>")]
    [InlineData("<code>a\\|&lt;img src=x onerror=alert(1)&gt;</code>")]
    [InlineData("see https://example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code>")]
    [InlineData("www.example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code>")]
    [InlineData("ht<b></b>tps://example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code>")]
    [InlineData("tel:1<kbd>&lt;img src=x onerror=alert(1)&gt;</kbd>")]
    public void UntrustedHtml_StripWritesNoElementOfTheInput(string payload)
    {
        string[] contexts =
        [
            "<p>{0}</p>",
            "<p>a<br>{0}</p>",
            "<h2>{0}</h2>",
            "<blockquote><p>{0}</p></blockquote>",
            "<ul><li>{0}</li></ul>",
            "<ol><li><p>a</p><p>{0}</p></li></ol>",
            "<dl><dt>{0}</dt><dd>{0}</dd></dl>",
            "<table><tr><th>{0}</th></tr><tr><td>{0}</td></tr></table>",
            "<table><tr><th>h</th></tr><tr><td><p>a</p><p>{0}</p></td></tr></table>",
            "<a href=\"https://example.com\">{0}</a>",
            "<p><strong>a{0}b</strong></p>",
            "<strong>a{0}b</strong>",
            "<mark>a{0}b</mark>",
        ];

        HtmlToMarkdownOptions[] optionSets =
        [
            new() { UnknownElementHandling = UnknownElementHandling.Strip },
            new() { UnknownElementHandling = UnknownElementHandling.Strip, KeyboardStyle = KeyboardStyle.CodeSpan, EmbeddedContentStyle = EmbeddedContentStyle.Link, CodeBlockStyle = CodeBlockStyle.Indented },
            new() { UnknownElementHandling = UnknownElementHandling.StripKeepContent, KeyboardStyle = KeyboardStyle.CodeSpan, EmbeddedContentStyle = EmbeddedContentStyle.Link, TableSpanHandling = TableSpanHandling.Duplicate },
        ];

        foreach (var context in contexts)
        {
            var html = string.Format(CultureInfo.InvariantCulture, context, payload);
            foreach (var options in optionSets)
            {
                var markdown = HtmlToMarkdown.Convert(html, options);
                foreach (var parseOptions in AutolinkParseOptions)
                {
                    var rendered = Markdown.MarkdownConverter.ToHtml(markdown, parseOptions);
                    var document = HtmlDocumentParser.ParseDocument(rendered);
                    foreach (var element in document.Descendants().OfType<Element>())
                    {
                        Assert.Contains(element.LocalName, MarkdownElements, message: $"The rendered Markdown contains a <{element.LocalName}> element.\nHTML: {html}\nMarkdown: {markdown}\nRendered: {rendered}");
                        foreach (var attribute in element.Attributes)
                        {
                            Assert.DoesNotStartWith("on", attribute.LocalName, StringComparison.OrdinalIgnoreCase, $"The rendered Markdown contains an event handler.\nHTML: {html}\nMarkdown: {markdown}\nRendered: {rendered}");
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void UntrustedHtml_CodeSpanWithLineBreaks()
    {
        var markdown = HtmlToMarkdown.Convert("<p><code>x&#10;&#10;&lt;img src=x onerror=alert(1)&gt;</code></p>", new() { UnknownElementHandling = UnknownElementHandling.Strip });
        Assert.Equal("`x  <img src=x onerror=alert(1)>`", markdown);
        Assert.Equal("<p><code>x  &lt;img src=x onerror=alert(1)&gt;</code></p>\n", Markdown.MarkdownConverter.ToHtml(markdown));
    }

    [Fact]
    public void UntrustedHtml_LinkTitleWithLineBreak()
    {
        var markdown = HtmlToMarkdown.Convert("<a href=\"https://example.com\" title=\"x&#10;<details open ontoggle=alert(1)>\">t</a>", new() { UnknownElementHandling = UnknownElementHandling.Strip });
        Assert.Equal("[t](https://example.com \"x&#10;&lt;details open ontoggle=alert(1)&gt;\")", markdown);
        Assert.Equal("<p><a href=\"https://example.com\" title=\"x\n&lt;details open ontoggle=alert(1)&gt;\">t</a></p>\n", Markdown.MarkdownConverter.ToHtml(markdown));
    }

    [Fact]
    public void UntrustedHtml_ImageAltWithLineBreak()
    {
        var markdown = HtmlToMarkdown.Convert("<img src=a alt=\"x&#10;<details open ontoggle=alert(1)>\">", new() { UnknownElementHandling = UnknownElementHandling.Strip });
        Assert.Equal("![x&#10;&lt;details open ontoggle=alert(1)&gt;](a)", markdown);
        Assert.Equal("<p><img src=\"a\" alt=\"x\n&lt;details open ontoggle=alert(1)&gt;\" /></p>\n", Markdown.MarkdownConverter.ToHtml(markdown));
    }

    [Fact]
    public void UntrustedHtml_LinkWithBlocksInText()
    {
        var html = "<ul><li><a href=\"https://example.com/?q=a&lt;img src=x onerror=x&gt;b c\">bar<ul><li><p>baz</p><p>bim</p></li></ul></a></li></ul>";
        var markdown = HtmlToMarkdown.Convert(html);
        Assert.Equal("- [bar baz bim](https://example.com/?q=a%3Cimg%20src=x%20onerror=x%3Eb%20c)", markdown);
        foreach (var parseOptions in new[] { Markdown.MarkdownParseOptions.Default, Markdown.MarkdownParseOptions.GitHubFlavored })
        {
            Assert.Equal(
                "<ul>\n<li><a href=\"https://example.com/?q=a%3Cimg%20src=x%20onerror=x%3Eb%20c\">bar baz bim</a></li>\n</ul>\n",
                Markdown.MarkdownConverter.ToHtml(markdown, parseOptions));
        }
    }

    [Theory]
    [InlineData("<a href=\"https://example.com/?q=a<img src=x onerror=x>b\">t</a>", "[t](https://example.com/?q=a%3Cimg%20src=x%20onerror=x%3Eb)")]
    [InlineData("<a href=\"https://example.com/\" title=\"https://a<img src=x onerror=x>`b\">t</a>", "[t](https://example.com/ \"https://a&lt;img src=x onerror=x&gt;&#96;b\")")]
    [InlineData("<img src=\"https://example.com/a`<img src=x onerror=x>\" alt=\"https://a<img src=x onerror=x>`b\">", "![https://a&lt;img src=x onerror=x&gt;&#96;b](https://example.com/a%60%3Cimg%20src=x%20onerror=x%3E)")]
    public void UntrustedHtml_LinkAndImageAttributesAreSafeAsText(string html, string expected)
    {
        // The destination, the title and the description must stay safe when the link or the image is not recognized,
        // for instance when its text holds a blank line: they are then read as text, where an autolink can end on a
        // backslash escape and leave the < to start raw HTML.
        var markdown = HtmlToMarkdown.Convert(html);
        Assert.Equal(expected, markdown);
        foreach (var text in new[] { markdown, "[a\n\nb" + markdown[1..] })
        {
            foreach (var parseOptions in new[] { Markdown.MarkdownParseOptions.Default, Markdown.MarkdownParseOptions.GitHubFlavored })
            {
                var rendered = Markdown.MarkdownConverter.ToHtml(text, parseOptions);
                var document = HtmlDocumentParser.ParseDocument(rendered);
                foreach (var element in document.Descendants().OfType<Element>())
                {
                    Assert.DoesNotContain(element.Attributes, attribute => attribute.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase));
                    Assert.NotEqual("code", element.LocalName);
                }
            }
        }
    }

    [Fact]
    public void UntrustedHtml_TableCellWithPipes()
    {
        var markdown = HtmlToMarkdown.Convert(
            "<table><tr><th>h</th></tr><tr><td><code>a|b</code> <a href=\"x|y\" title=\"c|d\">t</a> <img src=\"e|f\" alt=\"g|h\"></td></tr></table>",
            new() { UnknownElementHandling = UnknownElementHandling.Strip });
        Assert.Equal("| h |\n| --- |\n| `a\\|b` [t](x\\|y \"c\\|d\") ![g\\|h](e\\|f) |", markdown);
        Assert.Equal(
            "<table>\n<thead>\n<tr>\n<th>h</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td><code>a|b</code> <a href=\"x%7Cy\" title=\"c|d\">t</a> <img src=\"e%7Cf\" alt=\"g|h\" /></td>\n</tr>\n</tbody>\n</table>\n",
            Markdown.MarkdownConverter.ToHtml(markdown, Markdown.MarkdownParseOptions.GitHubFlavored));
    }

    [Fact]
    public void UntrustedHtml_PreInTableCell()
    {
        AssertHtmlToMarkdown(
            "<table><tr><th>h</th></tr><tr><td><pre>a|&lt;b&gt;\n\n  c</pre></td></tr></table>",
            "| h |\n| --- |\n| `a\\|<b>`<br>`  c` |",
            new() { CodeBlockStyle = CodeBlockStyle.Indented });
    }

    // --- Untrusted HTML: a tag written by the converter does not start an HTML block that holds the Markdown after it ---

    [Theory]
    [InlineData("<address>a</address>&lt;img src=x onerror=alert(1)//&gt;")]
    [InlineData("<p><sub>\n</sub>&lt;img src=x onerror=alert(1)//&gt;</p>")]
    [InlineData("<wbr><br>&lt;img src=x onerror=alert(1)//&gt;")]
    [InlineData("<p>a<br><center>b</center>&lt;img src=x onerror=alert(1)//&gt;</p>")]
    [InlineData("<address>a</address><code>&lt;img src=x onerror=alert(1)//&gt;</code>")]
    [InlineData("<p><sub>\n</sub><code>&lt;img src=x onerror=alert(1)//&gt;</code></p>")]
    [InlineData("<wbr><br><code>&lt;img src=x onerror=alert(1)//&gt;</code>")]
    [InlineData("a<br><br><wbr><br><code>&lt;img src=x onerror=alert(1)//&gt;</code>")]
    [InlineData("<ul><li>a<br><br><br><wbr><br><code>&lt;img src=x onerror=alert(1)//&gt;</code></li></ul>")]
    [InlineData("<address>a</address><a href=\"https://example.com\" title=\"&lt;img src=x onerror=alert(1)//&gt;\">b</a>")]
    [InlineData("<ul><li><menu>a</menu>&lt;img src=x onerror=alert(1)//&gt;</li></ul>")]
    [InlineData("<blockquote><search>a</search>&lt;img src=x onerror=alert(1)//&gt;</blockquote>")]
    [InlineData("<mark>a\n<center>b</center></mark><code>&lt;img src=x onerror=alert(1)//&gt;</code>")]
    [InlineData("<p><textarea>a</textarea><code>&lt;img src=x onerror=alert(1)//&gt;</code></p>")]
    [InlineData("<h1><center>a</center><code>&lt;img src=x onerror=alert(1)//&gt;</code></h1>")]
    [InlineData("<dl><dt><center>a</center><code>&lt;img src=x onerror=alert(1)//&gt;</code></dt><dd>b</dd></dl>")]
    [InlineData("<p>see https://example.com/x<code>&lt;img src=x onerror=alert(1)//&gt;</code></p>")]
    [InlineData("<address>a</address> www.example.com/x<code>&lt;img src=x onerror=alert(1)//&gt;</code>")]
    [InlineData("<p><mark>a</mark> ht<b></b>tps://example.com/x<code>&lt;img src=x onerror=alert(1)//&gt;</code></p>")]
    [InlineData("<table><tr><th>h</th></tr><tr><td><mark>a</mark> tel:1<code>&lt;img src=x onerror=alert(1)//&gt;</code></td></tr></table>")]
    public void UntrustedHtml_SanitizedHtmlWithDefaultOptions(string html)
    {
        var sanitizedHtml = Document.ParseHtml(html).Body!.InnerHtml;
        var markdown = HtmlToMarkdown.Convert(sanitizedHtml);
        foreach (var parseOptions in AutolinkParseOptions)
        {
            var rendered = Markdown.MarkdownConverter.ToHtml(markdown, parseOptions);
            var document = HtmlDocumentParser.ParseDocument(rendered);
            Assert.DoesNotContain(document.Descendants().OfType<Element>(), element => element.LocalName is "img");
        }
    }

    [Theory]
    [InlineData(UnknownElementHandling.Strip)]
    [InlineData(UnknownElementHandling.StripKeepContent)]
    public void UntrustedHtml_HtmlStyleWithLeadingLineBreak(UnknownElementHandling unknownElementHandling)
    {
        HtmlToMarkdownOptions[] optionSets =
        [
            new() { UnknownElementHandling = unknownElementHandling, SubscriptStyle = SubscriptStyle.Html },
            new() { UnknownElementHandling = unknownElementHandling, SuperscriptStyle = SuperscriptStyle.Html },
            new() { UnknownElementHandling = unknownElementHandling, UnderlineStyle = UnderlineStyle.Html },
            new() { UnknownElementHandling = unknownElementHandling, KeyboardStyle = KeyboardStyle.Html },
            new() { UnknownElementHandling = unknownElementHandling, KeyboardStyle = KeyboardStyle.Html, LineBreakStyle = LineBreakStyle.Backslash },
        ];

        foreach (var name in new[] { "sub", "sup", "u", "kbd" })
        {
            foreach (var html in new[] { $"<{name}><br>&lt;img src=x onerror=alert(1)//&gt;</{name}>", $"<p>a<br><{name}><br><code>&lt;img src=x onerror=alert(1)//&gt;</code><br></{name}>b</p>" })
            {
                foreach (var options in optionSets)
                {
                    var markdown = HtmlToMarkdown.Convert(html, options);
                    foreach (var parseOptions in new[] { Markdown.MarkdownParseOptions.Default, Markdown.MarkdownParseOptions.GitHubFlavored })
                    {
                        var rendered = Markdown.MarkdownConverter.ToHtml(markdown, parseOptions);
                        var document = HtmlDocumentParser.ParseDocument(rendered);
                        Assert.DoesNotContain(document.Descendants().OfType<Element>(), element => element.LocalName is "img");
                    }
                }
            }
        }
    }

    [Fact]
    public void RawHtml_TagAtTheStartOfALineWithMarkdownAfterIt()
    {
        AssertHtmlToMarkdown(
            "<address>a</address><code>&lt;b&gt;</code>",
            "&#32;<address>a</address>`<b>`");
        AssertHtmlToMarkdown(
            "<div>a<br><x-a>\n</x-a>b<br><center>c</center>d</div>",
            "a  \n<x-a>\n</x-a>b  \n&#32;<center>c</center>d");
        AssertHtmlToMarkdown(
            "a<br><wbr><br>b<br><br><wbr><br><code>&lt;b&gt;</code>",
            "a  \n<wbr>  \nb\n\n&#32;<wbr>  \n`<b>`");
    }

    [Fact]
    public void RawHtml_SingleElementIsAnHtmlBlock()
    {
        AssertHtmlToMarkdown("<p><center>a</center></p>", "<center>a</center>");
        AssertHtmlToMarkdown("<ul><li><center>a</center></li></ul>", "- <center>a</center>");
        AssertHtmlToMarkdown("<ul><li><center>a</center><ul><li>b</li></ul></li></ul>", "- &#32;<center>a</center>\n  - b");
    }

    [Fact]
    public void UntrustedHtml_HtmlStyleMovesLineBreaksOutsideTheTags()
    {
        AssertHtmlToMarkdown(
            "<p>a<sub><br>b<br></sub>c</p>",
            "a  \n<sub>b</sub>  \nc",
            new() { SubscriptStyle = SubscriptStyle.Html });
    }

    // --- Untrusted HTML: a URL of the text does not become an extended autolink that reads the code span after it ---

    // The only raw HTML is the <br> that separates the blocks of a table cell
    private static void AssertNoRawHtml(string markdown)
    {
        foreach (var parseOptions in AutolinkParseOptions)
        {
            var rawHtml = Markdown.MarkdownSyntaxTree.ParseText(markdown, parseOptions).GetRoot().DescendantNodes()
                .Where(node => node is Markdown.MarkdownRawHtmlSyntax { Html: not "<br>" } or Markdown.MarkdownHtmlBlockSyntax)
                .Select(node => node.ToString())
                .ToList();
            Assert.Empty(rawHtml, $"The Markdown holds raw HTML with {parseOptions.Extensions}.\nMarkdown: {markdown}");
        }
    }

    [Theory]
    [InlineData("see https://example.com/x", @"see https\://example.com/x")]
    [InlineData("HTTP://example.com/", @"HTTP\://example.com/")]
    [InlineData("1ftp://example.com/", @"1ftp\://example.com/")]
    [InlineData("whttps://example.com/", @"whttps\://example.com/")]
    [InlineData("www.example.com/", @"www\.example.com/")]
    [InlineData("(www.example.com/", @"(www\.example.com/")]
    [InlineData("mailto:a@example.com", @"mailto\:a@example.com")]
    [InlineData("tel:+123", @"tel\:+123")]
    [InlineData("https://example.com/&lt;b&gt;", @"https\://example.com/&lt;b&gt;")]
    [InlineData("xhttps://example.com/", "xhttps://example.com/")]
    [InlineData("https:/example.com/", "https:/example.com/")]
    [InlineData("awww.example.com/", "awww.example.com/")]
    [InlineData("WWW.example.com/", "WWW.example.com/")]
    [InlineData("hotel:+123", "hotel:+123")]
    public void ExtendedAutolink_InTextIsEscaped(string html, string expected)
    {
        var markdown = HtmlToMarkdown.Convert("<p>" + html + "<code>a &lt;img src=x onerror=alert(1)&gt;</code></p>");
        Assert.Equal(expected + "`a <img src=x onerror=alert(1)>`", markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void ExtendedAutolink_SplitOverSeveralElementsIsEscaped()
    {
        const string Code = "<code>a &lt;img src=x onerror=alert(1)&gt;</code>";
        var markdown = HtmlToMarkdown.Convert($"<p>ht<b></b>tps://example.com/{Code}</p><p><span>ww</span>w.example.com/{Code}</p><p>http<span>s:</span>//example.com/{Code}</p>");
        Assert.Equal(
            "https\\://example.com/`a <img src=x onerror=alert(1)>`\n\n" +
            "www\\.example.com/`a <img src=x onerror=alert(1)>`\n\n" +
            "https\\://example.com/`a <img src=x onerror=alert(1)>`",
            markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void ExtendedAutolink_InHeadingTableCellListAndDefinitionIsEscaped()
    {
        const string Text = "https://example.com/<code>a &lt;img src=x onerror=alert(1)&gt;</code>";
        var markdown = HtmlToMarkdown.Convert($"<h2>{Text}</h2><table><tr><th>{Text}</th></tr><tr><td><p>a</p><p>{Text}</p></td></tr></table><ul><li>{Text}<ul><li>b</li></ul></li></ul><dl><dt>{Text}</dt><dd>{Text}</dd></dl>");
        Assert.Equal(
            "## https\\://example.com/`a <img src=x onerror=alert(1)>`\n\n" +
            "| https\\://example.com/`a <img src=x onerror=alert(1)>` |\n| --- |\n| a<br>https\\://example.com/`a <img src=x onerror=alert(1)>` |\n\n" +
            "- https\\://example.com/`a <img src=x onerror=alert(1)>`\n  - b\n\n" +
            "https\\://example.com/`a <img src=x onerror=alert(1)>`\n:   https\\://example.com/`a <img src=x onerror=alert(1)>`",
            markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void ExtendedAutolink_InLinkTextDestinationAndTitleIsNotEscaped()
    {
        var markdown = HtmlToMarkdown.Convert("<p><a href=\"https://example.com/\" title=\"www.example.com\">https://example.com/ www.example.com</a> <img src=\"https://example.com/a.png\" alt=\"https://example.com/\"></p>");
        Assert.Equal("[https://example.com/ www.example.com](https://example.com/ \"www.example.com\") ![https://example.com/](https://example.com/a.png)", markdown);
        Assert.Equal(
            "<p><a href=\"https://example.com/\" title=\"www.example.com\">https://example.com/ www.example.com</a> <img src=\"https://example.com/a.png\" alt=\"https://example.com/\" /></p>\n",
            Markdown.MarkdownConverter.ToHtml(markdown, Markdown.MarkdownParseOptions.GitHubFlavored));
    }

    [Fact]
    public void ExtendedAutolink_InALinkThatIsNotReadIsEscaped()
    {
        // There are no links in links: the brackets around the link of the video are text, and so is the destination. The
        // brackets of a checkbox that does not start a list item are escaped: the parentheses after it are text.
        var markdown = HtmlToMarkdown.Convert(
            "<p><a href=\"https://example.com/\">a <video src=\"https://example.com/v.mp4\"></video> https://example.com/x</a><code>a &lt;img src=x onerror=alert(1)&gt;</code></p>" +
            "<p><input type=\"checkbox\">(https://example.com/x<code>a &lt;img src=x onerror=alert(1)&gt;</code>)</p>",
            new() { EmbeddedContentStyle = EmbeddedContentStyle.Link });
        Assert.Equal(
            "[a [https://example.com/v.mp4](https://example.com/v.mp4) https\\://example.com/x](https\\://example.com/)`a <img src=x onerror=alert(1)>`\n\n" +
            "\\[ \\](https\\://example.com/x`a <img src=x onerror=alert(1)>`)",
            markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void ExtendedAutolink_RawHtml()
    {
        // The text of an element written as raw HTML is Markdown, and its tags are left as they are. A paragraph that holds only
        // the element can be an HTML block, where a character reference is decoded, but a backslash is not an escape.
        AssertHtmlToMarkdown(
            "<p>a <x-a title=\"https://example.com/\">https://example.com/x</x-a></p><center>https://example.com/x</center>",
            "a <x-a title=\"https://example.com/\">https&#58;//example.com/x</x-a>\n\n<center>https&#58;//example.com/x</center>");

        // A table cell is inline content, where the element is inline HTML
        AssertHtmlToMarkdown(
            "<table><tr><th><x-a>https://example.com/x</x-a></th></tr></table>",
            "| <x-a>https&#58;//example.com/x</x-a> |\n| --- |");
    }

    // The backticks of two code spans that touch would make a single run, which closes neither: the code would be read as
    // Markdown or raw HTML
    [Theory]
    [InlineData("<p><code>a</code><code>b</code></p>", "`a` `b`")]
    [InlineData("<p><code>``</code><code>&lt;img src=x onerror=alert(1)&gt;</code></p>", "``` `` ``` `<img src=x onerror=alert(1)>`")]
    [InlineData("<p><code> ^`` </code><code>&lt;img src=x onerror=alert(1)&gt;</code></p>", "```  ^``  ``` `<img src=x onerror=alert(1)>`")]
    [InlineData("<p><code>a</code><span><code>&lt;img src=x onerror=alert(1)&gt;</code></span></p>", "`a` `<img src=x onerror=alert(1)>`")]
    [InlineData("<p><code>a\\</code><code>&lt;img src=x onerror=alert(1)&gt;</code></p>", "` a\\ ` `<img src=x onerror=alert(1)>`")]
    [InlineData("<p>a`<code>b</code></p>", "a\\``b`")]
    public void CodeSpan_AfterACodeSpanIsSeparated(string html, string expected)
    {
        var markdown = HtmlToMarkdown.Convert(html);
        Assert.Equal(expected, markdown);
        AssertNoRawHtml(markdown);
    }

    [Fact]
    public void Text_ExclamationMarkBeforeALinkIsEscaped()
    {
        AssertHtmlToMarkdown(
            "<p>Hi!<a href=\"https://example.com/\">a</a> \\!<a href=\"https://example.com/\">b</a></p>",
            "Hi\\![a](https://example.com/) \\\\\\![b](https://example.com/)");
    }

    // A checkbox is the marker of a task list item only at the start of the item, with whitespace after it. Elsewhere, its
    // brackets would make a link with the parentheses after it, or a link reference definition with a colon.
    [Theory]
    [InlineData("<p><input type=\"checkbox\">(javascript:alert(1))</p>", "\\[ \\](javascript:alert(1))")]
    [InlineData("<p><input type=\"checkbox\" checked>: javascript:alert(1)</p><p><input type=\"checkbox\" checked></p>", "\\[x\\]: javascript:alert(1)\n\n\\[x\\]")]
    [InlineData("<ul><li>a <input type=\"checkbox\"></li></ul>", "- a \\[ \\]")]
    [InlineData("<ul><li><input type=\"checkbox\">(javascript:alert(1))</li></ul>", "- [ ] (javascript:alert(1))")]
    [InlineData("<ul><li><input type=\"checkbox\" checked>Done</li></ul>", "- [x] Done")]
    [InlineData("<ul><li><p><input type=\"checkbox\" checked> Done</p><p>a</p></li></ul>", "- [x] Done\n\n  a")]
    public void Checkbox_IsATaskListMarkerOnlyAtTheStartOfAListItem(string html, string expected)
    {
        var markdown = HtmlToMarkdown.Convert(html);
        Assert.Equal(expected, markdown);

        var rendered = Markdown.MarkdownConverter.ToHtml(markdown, Markdown.MarkdownParseOptions.GitHubFlavored);
        Assert.Equal(expected.StartsWith("- [", StringComparison.Ordinal), rendered.Contains("<input", StringComparison.Ordinal));
        Assert.DoesNotContain("<a ", rendered, StringComparison.Ordinal);
    }

    // The text between the tags of an element passed through is Markdown in a paragraph: a backtick there would pair with
    // the ones of a code span written after it. A character reference renders the same, in a paragraph and in an HTML block.
    [Theory]
    [InlineData("<p><x-a>`</x-a><code>&lt;img src=x onerror=alert(1)&gt;</code></p>", "<x-a>&#96;</x-a>`<img src=x onerror=alert(1)>`")]
    [InlineData("<address>x = 33;\n`a</address><code>&lt;img src=x onerror=alert(1)//&gt;</code>", "&#32;<address>x = 33;\n&#96;a</address>`<img src=x onerror=alert(1)//>`")]
    [InlineData("<p><textarea title=\"`\">`</textarea><code>&lt;img src=x onerror=alert(1)&gt;</code></p>", "&#32;<textarea title=\"`\">&#96;</textarea>`<img src=x onerror=alert(1)>`")]
    [InlineData("<x-a>`a`</x-a>", "<x-a>&#96;a&#96;</x-a>")]
    public void RawHtml_BacktickOfTheTextIsACharacterReference(string html, string expected)
    {
        var markdown = HtmlToMarkdown.Convert(html);
        Assert.Equal(expected, markdown);

        foreach (var parseOptions in AutolinkParseOptions)
        {
            var rendered = Markdown.MarkdownConverter.ToHtml(markdown, parseOptions);
            Assert.DoesNotContain("<img", rendered, StringComparison.Ordinal);
        }
    }

    // The lines of an indented code block after a list would continue its last item, and the code would be read as Markdown
    // or raw HTML; after an indented code block, they would extend it. The code block is fenced there.
    [Theory]
    [InlineData("<ul><li>one</li></ul><pre><code>two\n&lt;img src=x onerror=alert(1)&gt;</code></pre>", "- one\n\n```\ntwo\n<img src=x onerror=alert(1)>\n```")]
    [InlineData("<ol start=\"10\"><li>one</li></ol><div><pre>two</pre><p>x</p></div>", "10. one\n\n```\ntwo\n```\n\nx")]
    [InlineData("<ul><li>a<ul><li>b</li></ul><pre>c</pre></li></ul>", "- a\n  - b\n\n  ```\n  c\n  ```")]
    [InlineData("<pre>a</pre><pre>b</pre>", "    a\n\n```\nb\n```")]
    [InlineData("<p>a</p><pre>b\n\nc</pre>", "a\n\n    b\n\n    c")]
    [InlineData("<hr><pre>b</pre>", "---\n\n    b")]
    public void IndentedCodeBlock_AfterAListIsFenced(string html, string expected)
    {
        var markdown = HtmlToMarkdown.Convert(html, new() { CodeBlockStyle = CodeBlockStyle.Indented });
        Assert.Equal(expected, markdown);
        AssertNoRawHtml(markdown);
    }

    // --- Rendering of the converted Markdown ---

    private static void AssertRendering(string html, string expectedMarkdown, string expectedRendering, HtmlToMarkdownOptions? options = null)
    {
        var markdown = HtmlToMarkdown.Convert(html, options ?? new());
        Assert.Equal(expectedMarkdown, markdown);

        var rendering = Markdown.MarkdownConverter.ToHtml(markdown, new Markdown.MarkdownParseOptions { Extensions = Markdown.MarkdownExtensions.Advanced });
        Assert.Equal(expectedRendering, rendering.Replace("\n", "", StringComparison.Ordinal));
    }

    // CommonMark opens or closes an emphasis only when the characters around the marker allow it
    [Theory]
    [InlineData("<b>Note:</b>text", "<strong>Note:</strong>text", "<strong>Note:</strong>text")]
    [InlineData("<b>Note:</b> text", "**Note:** text", "<strong>Note:</strong> text")]
    [InlineData("<i>(a)</i>s", "<em>(a)</em>s", "<em>(a)</em>s")]
    [InlineData("a<i>(b)</i>", "a<em>(b)</em>", "a<em>(b)</em>")]
    [InlineData("<b><code>x</code></b>y", "<strong>`x`</strong>y", "<strong><code>x</code></strong>y")]
    [InlineData("日本<b>「語」</b>です", "日本<strong>「語」</strong>です", "日本<strong>「語」</strong>です")]
    [InlineData("a<s>-b</s>", "a<del>\\-b</del>", "a<del>-b</del>")]
    [InlineData("a<b>€</b>b", "a<strong>€</strong>b", "a<strong>€</strong>b")]
    [InlineData("<b>Hello</b><b>World</b>", "**HelloWorld**", "<strong>HelloWorld</strong>")]
    [InlineData("<em>a</em><em>b</em>", "*ab*", "<em>ab</em>")]
    [InlineData("<em>a</em> <em>b</em>", "*a* *b*", "<em>a</em> <em>b</em>")]
    [InlineData("<s>a</s><s>b</s>", "~~ab~~", "<del>ab</del>")]
    [InlineData("<em>a<em>b</em></em>", "*ab*", "<em>ab</em>")]
    [InlineData("<b>a<i>b<strong>c</strong></i></b>", "**a*bc***", "<strong>a<em>bc</em></strong>")]
    [InlineData("<b><br>x</b>", "**x**", "<strong>x</strong>")]
    [InlineData("a<b><br>x</b>", "a  \n**x**", "a<br /><strong>x</strong>")]
    [InlineData("<b>x<br></b>y", "**x**  \ny", "<strong>x</strong><br />y")]
    [InlineData("<b>x<br>y</b>", "**x  \ny**", "<strong>x<br />y</strong>")]
    [InlineData("a<b> b </b>c", "a **b** c", "a <strong>b</strong> c")]
    [InlineData("<b><i>a</i></b>", "***a***", "<em><strong>a</strong></em>")]
    [InlineData("<b>a<i>b</i></b><i>c</i>", "**a*b***<em>c</em>", "<strong>a<em>b</em></strong><em>c</em>")]
    [InlineData("<i>a</i><b>b</b>", "*a***b**", "<em>a</em><strong>b</strong>")]
    [InlineData("<b><i>a</i>:<i>€</i></b>", "***a*:<em>€</em>**", "<strong><em>a</em>:<em>€</em></strong>")]
    public void Emphasis_IsRendered(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering("<p>" + html + "</p>", expectedMarkdown, "<p>" + expectedRendering + "</p>");
    }

    [Theory]
    [InlineData("a<em>b</em>c", "a*b*c", "a<em>b</em>c")]
    [InlineData("a<strong>b</strong>c", "a**b**c", "a<strong>b</strong>c")]
    [InlineData("a <strong>b</strong>, <em>c</em>", "a __b__, _c_", "a <strong>b</strong>, <em>c</em>")]
    [InlineData("<em>a</em><strong>b</strong>", "*a***b**", "<em>a</em><strong>b</strong>")]
    public void Emphasis_Underscore_IsRendered(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering("<p>" + html + "</p>", expectedMarkdown, "<p>" + expectedRendering + "</p>", new() { EmphasisMarker = EmphasisMarker.Underscore });
    }

    [Theory]
    [InlineData("<p>x<b> </b>y</p>", "x y")]
    [InlineData("<p>x<i> </i>y<s> </s>z</p>", "x y z")]
    [InlineData("<p><b> </b></p>", "")]
    [InlineData("<p>a <b> b</b></p>", "a **b**")]
    [InlineData("<p>a&nbsp;b</p>", "a\u00A0b")]
    [InlineData("<p>100&nbsp;000 € et 日本\u3000語</p>", "100\u00A0000 € et 日本\u3000語")]
    [InlineData("<p>&nbsp;a&nbsp;</p><p>&nbsp;</p><p>\u3000b</p>", "&nbsp;a&nbsp;\n\n&#x3000;b")]
    [InlineData("<p>a<br>&nbsp;b</p>", "a  \n&nbsp;b")]
    [InlineData("<table><tr><td>&nbsp;</td><td>1&nbsp;000</td></tr></table>", "|  | 1\u00A0000 |\n| --- | --- |")]
    public void Whitespace_OnlyTheAsciiWhitespaceIsCollapsed(string html, string expected)
    {
        AssertHtmlToMarkdown(html, expected);
    }

    [Theory]
    [InlineData("<a href=\"x\"><p>a</p><p>b</p></a>", "[a b](x)", "<p><a href=\"x\">a b</a></p>")]
    [InlineData("<a href=\"x\"><h2>Title</h2><p>desc</p></a>", "[Title desc](x)", "<p><a href=\"x\">Title desc</a></p>")]
    [InlineData("<a href=\"x\"><div>a</div></a><a href=\"y\"><div>b</div></a>", "[a](x)  \n[b](y)", "<p><a href=\"x\">a</a><br /><a href=\"y\">b</a></p>")]
    [InlineData("<a href=\"x\"><ul><li>a</li><li>b</li></ul></a>", "[a b](x)", "<p><a href=\"x\">a b</a></p>")]
    [InlineData("<a href=\"x\"><table><tr><td>a</td><td>b</td></tr></table></a>", "[a b](x)", "<p><a href=\"x\">a b</a></p>")]
    [InlineData("<a href=\"x\"><blockquote>a</blockquote><hr>b<pre>c\nd</pre></a>", "[a b `c` `d`](x)", "<p><a href=\"x\">a b <code>c</code> <code>d</code></a></p>")]
    [InlineData("<b>a<p>b</p></b>", "**a**\n\n**b**", "<p><strong>a</strong></p><p><strong>b</strong></p>")]
    [InlineData("<h1><p>a</p><p>b</p></h1>", "# a b", "<h1 id=\"a-b\">a b</h1>")]
    [InlineData("<span>a<div>b</div>c</span>", "a\n\nb\n\nc", "<p>a</p><p>b</p><p>c</p>")]
    public void BlocksInInlineElements_AreKeptApart(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering(html, expectedMarkdown, expectedRendering);
    }

    // The parser creates a link in a link for this invalid HTML
    [Fact]
    public void LinkInALink_IsText()
    {
        AssertRendering("<a href=\"x\">a<table><a href=\"y\">b</a></table></a>", "[ab](x)", "<p><a href=\"x\">ab</a></p>");
    }

    [Theory]
    [InlineData("<code>]:a</code>", "[<code>&#93;&#58;a</code>](x)", "<code>]:a</code>")]
    [InlineData("<mark>]:a</mark>", "[<mark>&#93;:a</mark>](x)", "<mark>]:a</mark>")]
    [InlineData("]:a", "[\\]:a](x)", "]:a")]
    public void LinkText_IsNotALinkReferenceDefinition(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering("<a href=\"x\">" + html + "</a>", expectedMarkdown, "<p><a href=\"x\">" + expectedRendering + "</a></p>");
    }

    [Theory]
    [InlineData("<b><ul><li><input type=\"checkbox\"> a</li></ul></b>", "- [ ] **a**")]
    [InlineData("<u><ul><li><input type=\"checkbox\" checked> a</li></ul></u>", "- [x] <u>a</u>")]
    public void TaskList_MarkerIsBeforeTheFormats(string html, string expected)
    {
        AssertHtmlToMarkdown(html, expected, new() { UnderlineStyle = UnderlineStyle.Html });
    }

    [Fact]
    public void BlocksInWrapper_TagsAreInEachParagraph()
    {
        AssertRendering("<u>a<p>b</p></u>c", "<u>a</u>\n\n<u>b</u>\n\nc", "<p><u>a</u></p><p><u>b</u></p><p>c</p>", new() { UnderlineStyle = UnderlineStyle.Html });
    }

    [Theory]
    [InlineData("<a href=\"/?a=1&amp;copy;=2\">x</a>", "[x](/?a=1&amp;copy;=2)", "<a href=\"/?a=1&amp;copy;=2\">x</a>")]
    [InlineData("<a href=\"/?q=&amp;lt;b&amp;#35;\">x</a>", "[x](/?q=&amp;lt;b&amp;#35;)", "<a href=\"/?q=&amp;lt;b&amp;#35;\">x</a>")]
    [InlineData("<a href=\"/?a=1&amp;b=2\">x</a>", "[x](/?a=1&b=2)", "<a href=\"/?a=1&amp;b=2\">x</a>")]
    [InlineData("<a href=\"\" title=\"t\">x</a>", "[x](<> \"t\")", "<a href=\"\" title=\"t\">x</a>")]
    [InlineData("<a href=\"\">x</a>", "[x]()", "<a href=\"\">x</a>")]
    [InlineData("<img src=\"/?a=1&amp;copy;=2\" alt=\"x\">", "![x](/?a=1&amp;copy;=2)", "<img src=\"/?a=1&amp;copy;=2\" alt=\"x\" />")]
    public void LinkDestination_IsKept(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering("<p>" + html + "</p>", expectedMarkdown, "<p>" + expectedRendering + "</p>");
    }

    [Fact]
    public void LinkDestination_DeeplyNestedParentheses()
    {
        var url = new string('(', 40) + new string(')', 40);
        var markdown = HtmlToMarkdown.Convert("<a href=\"" + url + "\">x</a>");
        Assert.Equal("<p><a href=\"" + url + "\">x</a></p>\n", Markdown.MarkdownConverter.ToHtml(markdown));
    }

    // CommonMark starts a new list when the marker changes, and only reads the number of the first item
    [Theory]
    [InlineData("<ul><li>a</li></ul><ul><li>b</li></ul><ul><li>c</li></ul>", "- a\n\n* b\n\n- c", "<ul><li>a</li></ul><ul><li>b</li></ul><ul><li>c</li></ul>")]
    [InlineData("<ol><li>a</li></ol><ol><li>b</li></ol>", "1. a\n\n1) b", "<ol><li>a</li></ol><ol><li>b</li></ol>")]
    [InlineData("<ul><li>a</li></ul><ol><li>b</li></ol><ul><li>c</li></ul>", "- a\n\n1. b\n\n- c", "<ul><li>a</li></ul><ol><li>b</li></ol><ul><li>c</li></ul>")]
    [InlineData("<ol><li>a</li><li value=\"5\">b</li><li>c</li></ol>", "1. a\n\n5) b\n6) c", "<ol><li>a</li></ol><ol start=\"5\"><li>b</li><li>c</li></ol>")]
    [InlineData("<ol><li value=\"2\">a</li><li value=\"3\">b</li><li value=\"x\">c</li></ol>", "2. a\n3. b\n4. c", "<ol start=\"2\"><li>a</li><li>b</li><li>c</li></ol>")]
    [InlineData("<ul><li><hr></li></ul>", "- ***", "<ul><li><hr /></li></ul>")]
    [InlineData("<ul><li>a<hr></li></ul>", "- a\n\n  ---", "<ul><li><p>a</p><hr /></li></ul>")]
    [InlineData("<ol><li><hr></li></ol>", "1. ---", "<ol><li><hr /></li></ol>")]
    [InlineData("<ul><li><ul><li><ul><li></li></ul></li></ul></li></ul>", "- - * ", "<ul><li><ul><li><ul><li></li></ul></li></ul></li></ul>")]
    public void Lists_AreKeptApart(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering(html, expectedMarkdown, expectedRendering);
    }

    [Theory]
    [InlineData('-', "- a\n\n* b", "- ***")]
    [InlineData('*', "* a\n\n- b", "* ---")]
    [InlineData('+', "+ a\n\n- b", "+ ***")]
    public void Lists_AreKeptApart_UnorderedListMarker(char marker, string expectedLists, string expectedThematicBreak)
    {
        var options = new HtmlToMarkdownOptions { UnorderedListMarker = marker };
        AssertRendering("<ul><li>a</li></ul><ul><li>b</li></ul>", expectedLists, "<ul><li>a</li></ul><ul><li>b</li></ul>", options);
        AssertRendering("<ul><li><hr></li></ul>", expectedThematicBreak, "<ul><li><hr /></li></ul>", options);
    }

    [Theory]
    [InlineData("<ul><li>a</li><ul><li>b</li></ul></ul>", "- a\n  - b", "<ul><li>a<ul><li>b</li></ul></li></ul>")]
    [InlineData("<ol><li>a</li><ol><li>b</li></ol></ol>", "1. a\n   1. b", "<ol><li>a<ol><li>b</li></ol></li></ol>")]
    [InlineData("<ul><ul><li>b</li></ul></ul>", "- - b", "<ul><li><ul><li>b</li></ul></li></ul>")]
    [InlineData("<ul>text<li>a</li><div>x</div></ul>", "- text\n- a\n- x", "<ul><li>text</li><li>a</li><li>x</li></ul>")]
    [InlineData("<ul><div><li>a</li><li>b</li></div></ul>", "- a\n- b", "<ul><li>a</li><li>b</li></ul>")]
    [InlineData("<ul><a href=\"x\"><li>a</li></a></ul>", "- [a](x)", "<ul><li><a href=\"x\">a</a></li></ul>")]
    [InlineData("<dl><div><dt>T</dt><dd>D</dd></div><div><dt>U</dt><dd>E</dd></div></dl>", "T\n:   D\n\nU\n:   E", "<dl><dt>T</dt><dd>D</dd><dt>U</dt><dd>E</dd></dl>")]
    [InlineData("<dl>text<dt>T</dt><dd>D</dd></dl>", "text\n\nT\n:   D", "<p>text</p><dl><dt>T</dt><dd>D</dd></dl>")]
    [InlineData("<table><caption>The <b>caption</b></caption><tr><td>a</td></tr></table>", "The **caption**\n\n| a |\n| --- |", "<p>The <strong>caption</strong></p><table><thead><tr><th>a</th></tr></thead></table>")]
    [InlineData("<table><caption>Cap</caption><colgroup><col></colgroup></table>", "Cap", "<p>Cap</p>")]
    public void ContentOfListsAndTables_IsKept(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering(html, expectedMarkdown, expectedRendering);
    }

    // A list interrupts a paragraph only when its first item is not empty and, for an ordered list, when it starts with 1
    [Theory]
    [InlineData('-')]
    [InlineData('*')]
    [InlineData('+')]
    public void NestedList_ThatCannotInterruptTheText(char marker)
    {
        var options = new HtmlToMarkdownOptions { UnorderedListMarker = marker };
        AssertRendering("<ul><li>a<ol start=\"2\"><li>b</li></ol></li></ul>", $"{marker} a\n\n  2. b", "<ul><li><p>a</p><ol start=\"2\"><li>b</li></ol></li></ul>", options);
        AssertRendering("<ul><li>a<ul><li></li></ul></li></ul>", $"{marker} a\n\n  {marker} ", "<ul><li><p>a</p><ul><li></li></ul></li></ul>", options);
        AssertRendering("<ul><li>a<ol><li></li></ol></li></ul>", $"{marker} a\n\n  1. ", "<ul><li><p>a</p><ol><li></li></ol></li></ul>", options);
        AssertRendering("<ul><li>a<ol><li>b</li></ol></li></ul>", $"{marker} a\n  1. b", "<ul><li>a<ol><li>b</li></ol></li></ul>", options);
        AssertRendering("<ul><li>a<ul><li>b</li></ul></li></ul>", $"{marker} a\n  {marker} b", "<ul><li>a<ul><li>b</li></ul></li></ul>", options);
    }

    [Theory]
    [InlineData("<table><tr><td>a</td><td><table><tr><td>x</td><td>y</td></tr></table></td></tr></table>", "| a | x y |\n| --- | --- |", "<table><thead><tr><th>a</th><th>x y</th></tr></thead></table>")]
    [InlineData("<table><tr><td>h</td></tr><tr><td><mark title=\"a|b\">c</mark></td></tr></table>", "| h |\n| --- |\n| <mark title=\"a&#124;b\">c</mark> |", "<table><thead><tr><th>h</th></tr></thead><tbody><tr><td><mark title=\"a&#124;b\">c</mark></td></tr></tbody></table>")]
    [InlineData("<table><tr><td><mark>a|b</mark><xmp>c|d</xmp></td></tr></table>", "| <mark>a&#124;b</mark><pre>c&#124;d</pre> |\n| --- |", "<table><thead><tr><th><mark>a|b</mark><pre>c|d</pre></th></tr></thead></table>")]
    [InlineData("<table><tr></tr></table>", "", "")]
    [InlineData("<table></table>", "", "")]
    [InlineData("<table><tr><td><h2>b</h2><blockquote>c</blockquote><hr><ul><li>d</li><li>e</li></ul></td></tr></table>", "| b<br>c<br>- d<br>- e |\n| --- |", "<table><thead><tr><th>b<br>c<br>- d<br>- e</th></tr></thead></table>")]
    public void TableCell_DoesNotBreakTheTable(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering(html, expectedMarkdown, expectedRendering);
    }

    [Theory]
    [InlineData("style=\"text-align: left; text-align: right\"", "---:")]
    [InlineData("style=\"text-align: left !important; text-align: right\"", ":---")]
    [InlineData("style=\"text-align: left; text-align: unknown\"", ":---")]
    [InlineData("style=\"text-align: unknown\" align=\"right\"", "---:")]
    [InlineData("style=\"text-align: left; text-align: justify\" align=\"right\"", "---")]
    [InlineData("style=\"\" align=\"center\"", ":---:")]
    public void TableCell_LastTextAlignDeclarationWins(string attributes, string expected)
    {
        AssertHtmlToMarkdown($"<table><tr><td {attributes}>a</td></tr></table>", $"| a |\n| {expected} |");
    }

    [Theory]
    [InlineData("<pre>line1<br>line2</pre>", "```\nline1\nline2\n```")]
    [InlineData("<pre><code>line1<br>line2</code></pre>", "```\nline1\nline2\n```")]
    [InlineData("<pre><div>line1</div><div>line2</div></pre>", "```\nline1\nline2\n```")]
    [InlineData("<pre><div>a</div><div><br></div><div>b\n</div><div>c</div></pre>", "```\na\n\nb\nc\n```")]
    [InlineData("<pre><table><tr><td>1</td><td>a</td></tr> <tr><td>2</td><td>b</td></tr></table></pre>", "```\n1\ta\n2\tb\n```")]
    [InlineData("<pre>a<script>s()</script><style>p{}</style></pre>", "```\na\n```")]
    [InlineData("<code>a<br>b</code>", "`a b`")]
    [InlineData("<code>a<script>s()</script></code>", "`a`")]
    public void Code_IsTheDisplayedText(string html, string expected)
    {
        AssertHtmlToMarkdown(html, expected);
    }

    [Theory]
    [InlineData("a<br>:-", "a  \n\\:-", "<p>a<br />:-</p>")]
    [InlineData("a<br>:-:", "a  \n\\:-:", "<p>a<br />:-:</p>")]
    [InlineData("a<br>: b", "a  \n\\: b", "<p>a<br />: b</p>")]
    [InlineData("a<br>:::b", "a  \n\\:::b", "<p>a<br />:::b</p>")]
    [InlineData("a<br>:) b", "a  \n:) b", "<p>a<br />:) b</p>")]
    [InlineData("<p> # a</p>", "\\# a", "<p># a</p>")]
    [InlineData("<div>\n  + a</div>", "\\+ a", "<p>+ a</p>")]
    [InlineData("<span> </span>- a", "\\- a", "<p>- a</p>")]
    [InlineData("a<br> 1. b<br> - c", "a  \n1\\. b  \n\\- c", "<p>a<br />1. b<br />- c</p>")]
    [InlineData("~<b></b>~a~<b></b>~", "\\~\\~a\\~\\~", "<p>~~a~~</p>")]
    [InlineData("a ~b~ c", "a \\~b\\~ c", "<p>a ~b~ c</p>")]
    [InlineData("&amp;<b></b>lt;x", "&amp;lt;x", "<p>&amp;lt;x</p>")]
    [InlineData("<h1>Learn C #</h1>", "# Learn C \\#", "<h1 id=\"learn-c\">Learn C #</h1>")]
    [InlineData("<h1>a ##</h1>", "# a \\##", "<h1 id=\"a\">a ##</h1>")]
    [InlineData("<h1>C#</h1>", "# C#", "<h1 id=\"c\">C#</h1>")]
    public void Text_IsNotReadAsMarkdown(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering(html, expectedMarkdown, expectedRendering);
    }

    [Theory]
    [InlineData("<h1>1. a</h1>", "1\\. a\n=====", "<h1 id=\"a\">1. a</h1>")]
    [InlineData("<h2>: a</h2>", "\\: a\n----", "<h2 id=\"a\">: a</h2>")]
    [InlineData("<h2>a #</h2>", "a #\n---", "<h2 id=\"a\">a #</h2>")]
    public void SetextHeading_IsNotReadAsAnotherBlock(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering(html, expectedMarkdown, expectedRendering, new() { HeadingStyle = HeadingStyle.Setext });
    }

    [Fact]
    public void IndentedCodeBlock_AfterADefinitionListIsFenced()
    {
        AssertRendering("<dl><dt>a</dt><dd>b</dd></dl><pre>x</pre>", "a\n:   b\n\n```\nx\n```", "<dl><dt>a</dt><dd>b</dd></dl><pre><code>x</code></pre>", new() { CodeBlockStyle = CodeBlockStyle.Indented });
    }

    // --- Limits ---

    [Fact]
    public void Limits_Defaults()
    {
        var options = new HtmlToMarkdownOptions();
        Assert.Equal(1_000_000, options.MaxInputLength);
        Assert.Equal(100_000, options.MaxElementCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxInputLength = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxElementCount = -1);
    }

    [Fact]
    public void Limits_MaxInputLength()
    {
        Assert.Equal("abc", HtmlToMarkdown.Convert("abc", new() { MaxInputLength = 3 }));
        var exception = Assert.Throws<ArgumentException>(() => HtmlToMarkdown.Convert("abcd", new() { MaxInputLength = 3 }));
        Assert.Contains(nameof(HtmlToMarkdownOptions.MaxInputLength), exception.Message);
    }

    [Fact]
    public void SelectedContentIsNotFilled()
    {
        // The selected option is converted once
        var markdown = HtmlToMarkdown.Convert("<select><button><selectedcontent></selectedcontent></button><option>abc</option></select>");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(markdown, "abc", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(10)));

        // Each template starts a new select, whose option contains the next one
        var nested = string.Concat(Enumerable.Repeat("<select><button><selectedcontent></selectedcontent><selectedcontent></selectedcontent></button><option selected><template>", 40)) + "<i>a</i>";
        Assert.HasCountLessThan(2 * nested.Length, HtmlToMarkdown.Convert(nested));
    }

    [Fact]
    public void Limits_MaxElementCount()
    {
        Assert.Equal("abc", HtmlToMarkdown.Convert("abc", new() { MaxElementCount = 0 }));
        Assert.Equal("a\n\nb", HtmlToMarkdown.Convert("<p>a</p><p>b</p>", new() { MaxElementCount = 2 }));
        Assert.Equal("a\n\nb", HtmlToMarkdown.Convert("<p>a</p><p>b</p>", new() { MaxElementCount = int.MaxValue }));
        var exception = Assert.Throws<ArgumentException>(() => HtmlToMarkdown.Convert("<p>a</p><p>b</p>", new() { MaxElementCount = 1 }));
        Assert.Contains(nameof(HtmlToMarkdownOptions.MaxElementCount), exception.Message);
    }

    [Fact]
    public void Limits_FormattingElementsRecreatedInEachParagraph()
    {
        var html = "<p>" + string.Concat(Enumerable.Range(0, 13).Select(i => $"<b id={i}>")) + string.Concat(Enumerable.Repeat("<p>y", 20_000));
        Assert.Throws<ArgumentException>(() => HtmlToMarkdown.Convert(html));
    }

    // The size of the output of nested containers grows with the square of the depth: the deepest ones are not written
    [Theory]
    [InlineData("<blockquote>x")]
    [InlineData("<ol><li>x")]
    [InlineData("<ul><li>x")]
    [InlineData("<dl><dt>x<dd>x")]
    public void DeeplyNestedContainers_HaveABoundedCost(string html)
    {
        const int Depth = 4_000;
        var input = string.Concat(Enumerable.Repeat(html, Depth));

        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        var markdown = HtmlToMarkdown.Convert(input);
        allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;

        Assert.Equal(input.Count(c => c is 'x'), markdown.Count(c => c is 'x'));
        Assert.HasCountLessThan(Depth * 1_000, markdown);
        Assert.True(allocatedBytes < 200_000_000, $"The conversion allocates {allocatedBytes} bytes");
    }

    // One conversion of a document that is 8 times larger takes about as long as 8 conversions of the small one, and 8 times
    // longer when the time is quadratic. The time is the CPU time of the thread, so the time spent waiting for a core on a
    // busy CI runner does not count. A garbage collection can still land in one measurement, so a conversion that looks
    // quadratic is measured again before failing.
    [Theory]
    [InlineData("<b><i>", "x<br><br>")]
    [InlineData("<b><i><s>", "x<br><br><a href=x>y</a>")]
    [InlineData("<a href=x>", "<i>a<b>b</b></i><b>c<i>d</i></b>")]
    [InlineData("<b><a href=x>", "<b>a<i>b</i></b><i>c</i> ")]
    [InlineData("<b>", "<i>a<s>b</s></i><s>c<i>d</i></s>")]
    public void LongInlineContent_TimeIsLinear(string start, string content)
    {
        const int Count = 4_000;
        const int Factor = 8;
        var options = new HtmlToMarkdownOptions { MaxElementCount = int.MaxValue };
        var smallDocument = ParseDocument(Count);
        var largeDocument = ParseDocument(Count * Factor);
        Measure(smallDocument, conversions: Factor);

        var small = TimeSpan.MaxValue;
        var large = TimeSpan.MaxValue;
        for (var attempt = 0; attempt < 5 && !IsLinear(); attempt++)
        {
            small = Min(small, Measure(smallDocument, conversions: Factor));
            large = Min(large, Measure(largeDocument, conversions: 1));
        }

        Assert.True(IsLinear(), $"{Factor} conversions of the small document took {small} of CPU time, and one of the large document took {large}");

        bool IsLinear() => large < TimeSpan.MaxValue && large <= (small * 3) + TimeSpan.FromMilliseconds(50);

        static TimeSpan Min(TimeSpan left, TimeSpan right) => left < right ? left : right;

        Document ParseDocument(int count) => HtmlDocumentParser.ParseDocument(start + string.Concat(Enumerable.Repeat(content, count)));

        TimeSpan Measure(Document document, int conversions)
        {
            var stopwatch = ThreadCpuStopwatch.StartNew();
            for (var i = 0; i < conversions; i++)
            {
                _ = HtmlToMarkdown.Convert(document, options);
            }

            return stopwatch.Elapsed;
        }
    }

    [Fact]
    public void DeeplyNestedElements_MemoryIsLinear()
    {
        var options = new HtmlToMarkdownOptions { UnknownElementHandling = UnknownElementHandling.StripKeepContent };
        GetAllocatedBytes(10);
        var small = GetAllocatedBytes(4_000);
        var large = GetAllocatedBytes(8_000);
        Assert.True(large < small * 3, $"{small} bytes, then {large} bytes");

        long GetAllocatedBytes(int depth)
        {
            var html = string.Concat(Enumerable.Repeat("<x>a", depth));
            var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
            Assert.HasCount(depth, HtmlToMarkdown.Convert(html, options));
            return GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;
        }
    }

    // The marker of the list and an indented code made of the same character are a thematic break, and + followed by - starts a
    // grid table: the code is fenced
    [Theory]
    [InlineData('-', "<ul><li><pre>---</pre></li></ul>", "- ```\n  ---\n  ```", "<ul><li><pre><code>---</code></pre></li></ul>")]
    [InlineData('-', "<ul><li><pre>- -\n\nx</pre></li></ul>", "- ```\n  - -\n\n  x\n  ```", "<ul><li><pre><code>- -x</code></pre></li></ul>")]
    [InlineData('*', "<ul><li><pre>**</pre></li></ul>", "* ```\n  **\n  ```", "<ul><li><pre><code>**</code></pre></li></ul>")]
    [InlineData('-', "<ul><li><ul><li><pre>-</pre></li></ul></li></ul>", "- - ```\n    -\n    ```", "<ul><li><ul><li><pre><code>-</code></pre></li></ul></li></ul>")]
    [InlineData('+', "<ul><li><pre>---</pre></li></ul>", "+ ```\n  ---\n  ```", "<ul><li><pre><code>---</code></pre></li></ul>")]
    [InlineData('-', "<ul><li><pre>-</pre></li></ul>", "-     -", "<ul><li><pre><code>-</code></pre></li></ul>")]
    [InlineData('-', "<ul><li><pre>***</pre></li></ul>", "-     ***", "<ul><li><pre><code>***</code></pre></li></ul>")]
    [InlineData('-', "<ol><li><pre>---</pre></li></ol>", "1.     ---", "<ol><li><pre><code>---</code></pre></li></ol>")]
    [InlineData('-', "<ul><li>a<pre>---</pre></li></ul>", "- a\n\n      ---", "<ul><li><p>a</p><pre><code>---</code></pre></li></ul>")]
    public void IndentedCodeBlock_ThatWouldBeAThematicBreakIsFenced(char marker, string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering(html, expectedMarkdown, expectedRendering, new() { CodeBlockStyle = CodeBlockStyle.Indented, UnorderedListMarker = marker });
    }

    // The marker of the sublist and an empty row would be the header of a table that starts in the text
    [Theory]
    [InlineData("<ul><li>a<ul><li><table><tr><td></td></tr></table></li></ul></li></ul>", "- a\n\n  - |  |\n    | --- |", "<ul><li><p>a</p><ul><li><table><thead><tr><th></th></tr></thead></table></li></ul></li></ul>")]
    [InlineData("<ul><li>a<ul><li><ul><li><table><tr><td></td></tr></table></li></ul></li></ul></li></ul>", "- a\n\n  - - |  |\n      | --- |", "<ul><li><p>a</p><ul><li><ul><li><table><thead><tr><th></th></tr></thead></table></li></ul></li></ul></li></ul>")]
    public void NestedList_ThatStartsWithAnEmptyTableRow(string html, string expectedMarkdown, string expectedRendering)
    {
        AssertRendering(html, expectedMarkdown, expectedRendering);
    }

    // The lines of an attribute value are not lines of the Markdown, where they would be escaped or start a block
    [Theory]
    [InlineData("<p>a <x-a title=\"q\n- r\n\n# s\">c</x-a></p>", "a <x-a title=\"q&#10;- r&#10;&#10;# s\">c</x-a>")]
    [InlineData("<ul><li><x-a title=\"q\n  - r\">c</x-a></li></ul>", "- <x-a title=\"q&#10;  - r\">c</x-a>")]
    [InlineData("<center title=\"q\n\nr\">c</center>", "<center title=\"q&#10;&#10;r\">c</center>")]
    public void RawHtml_LineBreaksOfAttributeValuesAreKept(string html, string expectedMarkdown)
    {
        AssertHtmlToMarkdown(html, expectedMarkdown);

        var rendering = Markdown.MarkdownConverter.ToHtml(expectedMarkdown);
        var expectedTitle = HtmlDocumentParser.ParseDocument(html).QuerySelector("[title]")!.GetAttribute("title");
        Assert.Equal(expectedTitle, HtmlDocumentParser.ParseDocument(rendering).QuerySelector("[title]")!.GetAttribute("title"));
    }

    // The lines of an element written as inline HTML can start an HTML block, where the paragraph would end
    [Fact]
    public void RawHtml_LineOfAnInlineElementDoesNotStartAnHtmlBlock()
    {
        AssertRendering("<x-a>x\n<center>y\n- a</center></x-a>", "<x-a>x\n&#32;<center>y\n\\- a</center></x-a>", "<p><x-a>x <center>y- a</center></x-a></p>");
    }

    // --- Nodes ---

    [Fact]
    public void ConvertNode()
    {
        #region HtmlToMarkdown_Node
        var document = HtmlDocumentParser.ParseDocument("""
            <html>
            <head><title>My page</title></head>
            <body><nav>Menu</nav><main><h1>Title</h1><p>Text</p></main></body>
            </html>
            """);

        // The content of the body: the head is ignored
        Assert.Equal("Menu\n\n# Title\n\nText", HtmlToMarkdown.Convert(document));

        // The content of an element
        Assert.Equal("# Title\n\nText", HtmlToMarkdown.Convert(document.QuerySelector("main")!));
        #endregion
    }

    [Fact]
    public void ConvertNode_DocumentElement()
    {
        var document = HtmlDocumentParser.ParseDocument("<title>t</title><h1>a</h1>");
        Assert.Equal("# a", HtmlToMarkdown.Convert(document.DocumentElement!));
    }

    [Fact]
    public void ConvertNode_DoesNotChangeTheNode()
    {
        const string Html = "<p>a<script>b</script><x-a>`\n\nc</x-a></p><table><tbody><tr><td><x-a>|\n</x-a></td></tr></tbody></table>";
        var document = HtmlDocumentParser.ParseDocument(Html);
        var markdown = HtmlToMarkdown.Convert(document, new() { MaxInputLength = 0, MaxElementCount = 0 });
        Assert.Equal(HtmlToMarkdown.Convert(Html), markdown);
        Assert.Equal(Html, document.Body!.InnerHtml);
    }

    // --- Text of the elements written as raw HTML ---

    private static readonly Markdown.MarkdownParseOptions[] RawHtmlTextParseOptions =
    [
        new() { Extensions = Markdown.MarkdownExtensions.Tables | Markdown.MarkdownExtensions.DefinitionLists },
        new() { Extensions = Markdown.MarkdownExtensions.GitHubFlavored | Markdown.MarkdownExtensions.DefinitionLists | Markdown.MarkdownExtensions.Footnotes },
        new() { Extensions = Markdown.MarkdownExtensions.PipeTables | Markdown.MarkdownExtensions.TaskLists | Markdown.MarkdownExtensions.Strikethrough | Markdown.MarkdownExtensions.DefinitionLists | Markdown.MarkdownExtensions.MarkdigAutolinks | Markdown.MarkdownExtensions.Mathematics },
        new() { Extensions = Markdown.MarkdownExtensions.Advanced },
    ];

    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("![x](https://example.com/i.png)")]
    [InlineData("[x][y] [y] [^1]")]
    [InlineData("&lt;https://example.com/&gt; https://example.com/ www.example.com")]
    [InlineData("*a* **b** _c_ __d__ ***e***")]
    [InlineData("~~a~~ ~b~")]
    [InlineData("\\* \\[ \\&lt;")]
    [InlineData("$a$ $$b$$ $ c $")]
    [InlineData("a | b")]
    [InlineData("&amp;lt;b&amp;gt; &amp;#42;")]
    [InlineData("`a` ``b``")]
    [InlineData("a\n- b\n* c\n+ d\n1. e\n# f\n> g")]
    [InlineData("a\n===\nb\n---\nc\n~~~\nd")]
    [InlineData("a | b\n--- | ---\nc | d")]
    [InlineData("| a | b |\n---|\n: c")]
    [InlineData("a\\\nb  \nc")]
    [InlineData("a\\ \nb\\  \nc\\\t\nd\\  ")]
    [InlineData("a\n\n[x]: y\n\n    c")]
    [InlineData("==a== =b= ===c=== == d ==")]
    [InlineData("++a++ +b+ C++ i++; ++ d ++")]
    [InlineData("^a^ 2^10^ ^^b^^ ^ c ^")]
    [InlineData("\"\"a\"\" \"b\" \"\"\"c\"\"\"")]
    [InlineData("::a:: std::vector ::: b")]
    [InlineData("{#id .class title=a} a{.b} {{ c }} {}{d}")]
    [InlineData("a\n^^^ b\nc\n^^^\n^^ d\n^^e")]
    [InlineData("a\na. b\niv. c\nB) d")]
    public void RawHtmlText_RendersTheSameText(string text)
    {
        string[] containers =
        [
            "{0}", "<p>a {0} b</p>", "<p>a<br>{0}</p>", "<h2>{0}</h2>", "<h2>a {0}</h2>", "<ul><li>{0}</li><li>a {0}</li></ul>", "<blockquote>{0}</blockquote>",
            "<table><tr><td>{0}</td><td>a {0}</td></tr><tr><td>{0}</td><td>b</td></tr></table>", "<dl><dt>{0}</dt><dd>{0}</dd></dl>",
        ];

        foreach (var container in containers)
        {
            var html = container.Replace("{0}", $"<x-a>{text}</x-a>", StringComparison.Ordinal);
            var markdown = HtmlToMarkdown.Convert(html);
            foreach (var parseOptions in RawHtmlTextParseOptions)
            {
                var body = HtmlDocumentParser.ParseDocument(Markdown.MarkdownConverter.ToHtml(markdown, parseOptions)).Body!;
                var message = $"HTML: {html}\nMarkdown: {markdown}\nRendered: {body.InnerHtml}";
                var texts = body.QuerySelectorAll("x-a").Select(element => NormalizeText(element.TextContent)).ToArray();
                Assert.Equal(Enumerable.Repeat(NormalizeText(HtmlDocumentParser.ParseDocument(text).Body!.TextContent), html.Split("<x-a>").Length - 1), texts, message);
                Assert.Empty(body.QuerySelectorAll("x-a *:not(br)"), message);
            }
        }

        // The line breaks of a table cell are elements
        static string NormalizeText(string? value) => string.Concat((value ?? "").Where(c => !char.IsWhiteSpace(c)));
    }

    [Theory]
    [InlineData("<u>[x](y)</u>", "<u>&#91;x&#93;(y)</u>")]
    [InlineData("<u>*a* ~~b~~ _c_</u>", "<u>&#42;a&#42; &#126;&#126;b&#126;&#126; &#95;c&#95;</u>")]
    [InlineData("<u>a\\*</u>", "<u>a&#92;&#42;</u>")]
    [InlineData("<u>2 * 3, snake_case, ~ 5: a.b (c) C:\\dir, 50% + 1 - x = y! #tag, a@example.com</u>", null)]
    [InlineData("<u>==a== a == b</u>", "<u>&#61;&#61;a&#61;&#61; a == b</u>")]
    [InlineData("<u>C++, 1 ++ 2</u>", "<u>C&#43;&#43;, 1 ++ 2</u>")]
    [InlineData("<u>2^10, 2 ^ 10</u>", "<u>2&#94;10, 2 ^ 10</u>")]
    [InlineData("<u>\"a\" \"\"b\"\"</u>", "<u>\"a\" &#34;&#34;b&#34;&#34;</u>")]
    [InlineData("<u>a::b, c: d</u>", "<u>a&#58;&#58;b, c: d</u>")]
    [InlineData("<u>{.a} {{b}} { 1, 2 } {\"c\": 3}</u>", "<u>&#123;.a} &#123;&#123;b}} { 1, 2 } {\"c\": 3}</u>")]
    [InlineData("<u>=<script>x</script>=a==</u>", "<u>&#61;&#61;a&#61;&#61;</u>")]
    [InlineData("<u>1. a</u>", null)]
    [InlineData("<u>a|b</u>", null)]
    [InlineData("<u>$5 and $10</u>", null)]
    public void RawHtmlText_EscapesOnlyTheSyntax(string html, string? expectedMarkdown)
    {
        AssertHtmlToMarkdown("a " + html, "a " + (expectedMarkdown ?? html));
        AssertHtmlToMarkdown($"<h1>a {html}</h1>", "# a " + (expectedMarkdown ?? html));
        AssertHtmlToMarkdown($"<ul><li>a {html}</li></ul>", "- a " + (expectedMarkdown ?? html));
    }

    // The spaces before the line break are removed: the backslash would escape the br tag
    [Theory]
    [InlineData("a\\\nb", "a&#92;<br>b")]
    [InlineData("a\\  \nb", "a&#92;<br>b")]
    [InlineData("a\\  \n", "a&#92;<br>")]
    [InlineData("a\\ <o:p>\nb</o:p>", "a&#92;<br>b")]
    [InlineData("a\\ b\nc", "a\\ b<br>c")]
    public void RawHtmlText_BackslashBeforeLineBreakInTableCell(string text, string expectedMarkdown)
    {
        AssertHtmlToMarkdown($"<table><tr><td><mark>{text}</mark></td></tr></table>", $"| <mark>{expectedMarkdown}</mark> |\n| --- |");
    }

    [Fact]
    public void RawHtmlText_KeepsTheElementsOfTheContent()
    {
        AssertHtmlToMarkdown(
            "a <u>[<a href=\"x_y*z\" title=\"[a](b)\">b</a>](c) <em>d</em> <img src=\"i.png\" alt=\"*e*\"></u>",
            "a <u>&#91;<a href=\"x_y*z\" title=\"[a](b)\">b</a>&#93;(c) <em>d</em> <img src=\"i.png\" alt=\"*e*\"></u>");
    }

    // The text of these elements is not decoded by the browser: it cannot have character references
    [Theory]
    [InlineData("<div>a <xmp class=\"c\">[x](y) <b> &lt; **z**</xmp></div>", "a <pre class=\"c\">&#91;x&#93;(y) &lt;b&gt; &amp;lt; &#42;&#42;z&#42;&#42;</pre>")]
    [InlineData("<div>a <mark><plaintext>*b*</div>", "a <mark><pre>&#42;b&#42;&lt;/div&gt;&lt;/body&gt;</pre></mark>")]
    [InlineData("<div>a <xmp>\n\nb</xmp></div>", "a <pre><!---->\n&#32;<!---->\nb</pre>")]
    [InlineData("<div>a <iframe src=\"x\"><img src=i onerror=e></iframe></div>", "a <iframe src=\"x\"></iframe>")]
    [InlineData("<div>a <noembed>[x](y)</noembed><noframes>`b`</noframes></div>", "a <noembed></noembed><noframes></noframes>")]
    [InlineData("<div>a <iframe src=\"x\">Your browser does not support frames.</iframe></div>", "a <iframe src=\"x\">Your browser does not support frames.</iframe>")]
    [InlineData("<table><tr><td><mark>a|b</mark><xmp>c|d\ne</xmp></td></tr></table>", "| <mark>a&#124;b</mark><pre>c&#124;d<br>e</pre> |\n| --- |")]
    public void RawHtml_RawTextIsNotMarkdown(string html, string expectedMarkdown)
    {
        AssertHtmlToMarkdown(html, expectedMarkdown);

        // The tag filter of GitHub Flavored Markdown writes the tags of these elements as text
        var rendered = HtmlDocumentParser.ParseDocument(Markdown.MarkdownConverter.ToHtml(expectedMarkdown, new Markdown.MarkdownParseOptions { Extensions = Markdown.MarkdownExtensions.GitHubFlavored })).Body!;
        Assert.Empty(rendered.QuerySelectorAll("a, img, strong, em, b, code"));
    }

    [Fact]
    public void RawHtml_RawTextOfTheTablesWrittenAsHtmlIsNotHtml()
    {
        AssertHtmlToMarkdown(
            "<table><tr><td colspan=\"2\"><xmp><img src=i></xmp><iframe><img src=i></iframe></td></tr></table>",
            "<table><tbody><tr><td colspan=\"2\"><pre>&lt;img src=i&gt;</pre><iframe></iframe></td></tr></tbody></table>",
            new() { ComplexTableHandling = ComplexTableHandling.Html });
    }

    // Markdown would read these tags as text, or as an autolink
    [Theory]
    [InlineData("<p>a <o:p>*b*</o:p></p>", @"a \*b\*")]
    [InlineData("<p>a <javascript:alert(1)>b</p>", "a b")]
    [InlineData("<p>a <u>b<st1:place>c <i>d</i></st1:place>e</u></p>", "a <u>bc <i>d</i>e</u>")]
    [InlineData("<p>a <u [x](y) title=\"t\" @click=\"c\">b</u></p>", "a <u title=\"t\">b</u>")]
    [InlineData("<p>a <u :x=\"1\" _y=\"2\" data-z.w=\"3\">b</u></p>", "a <u :x=\"1\" _y=\"2\" data-z.w=\"3\">b</u>")]
    public void RawHtml_TagsThatMarkdownDoesNotReadAreRemoved(string html, string expectedMarkdown)
    {
        AssertHtmlToMarkdown(html, expectedMarkdown);
    }

    // --- Formulas ---

    // Two dollars that can hold a formula are escaped, and the prices stay as they are
    [Theory]
    [InlineData("price: $5", "price: $5")]
    [InlineData("$5 and $10", "$5 and $10")]
    [InlineData("$5-$10", "$5-$10")]
    [InlineData("5$ and 10$", "5$ and 10$")]
    [InlineData("a $x$ b", @"a \$x$ b")]
    [InlineData("a $5 or 6$ b", @"a \$5 or 6$ b")]
    [InlineData("a $ x $ b", @"a \$ x $ b")]
    [InlineData("a $$x$$ b", @"a \$\$x\$\$ b")]
    [InlineData("$$", @"\$\$")]
    [InlineData("$x <code>a$</code>", @"\$x `a$`")]
    [InlineData("<code>$x$</code>", "`$x$`")]
    [InlineData("a $x <u>b$</u>", @"a \$x <u>b$</u>")]
    [InlineData("<h1>$x$</h1>", @"# \$x$")]
    [InlineData("<p>$x</p><p>y$</p>", "$x\n\ny$")]
    [InlineData("<table><tr><td>$1.20</td><td>$10</td></tr></table>", "| $1.20 | $10 |\n| --- | --- |")]
    [InlineData("<table><tr><td>$a</td><td>b$</td></tr></table>", "| \\$a | b$ |\n| --- | --- |")]
    public void Formula_IsEscaped(string html, string expectedMarkdown)
    {
        AssertHtmlToMarkdown(html, expectedMarkdown);

        var withoutFormulas = Markdown.MarkdownExtensions.PipeTables;
        Assert.Equal(
            Markdown.MarkdownConverter.ToHtml(expectedMarkdown, new Markdown.MarkdownParseOptions { Extensions = withoutFormulas }),
            Markdown.MarkdownConverter.ToHtml(expectedMarkdown, new Markdown.MarkdownParseOptions { Extensions = withoutFormulas | Markdown.MarkdownExtensions.Mathematics }));
    }

    // --- Limits of the document ---

    [Theory]
    [InlineData("<ol start=\"999000\"><li>", "</li></ol>")]
    [InlineData("<ul><li>", "</li></ul>")]
    [InlineData("<blockquote>", "</blockquote>")]
    [InlineData("<dl><dt>t</dt><dd>", "</dd></dl>")]
    public void NestedContainers_TheirMarkersAreLimited(string start, string end)
    {
        // Each of the 50,000 lines would start with the markers of 64 containers
        var code = string.Concat(Enumerable.Repeat("a\n", 50_000));
        var html = string.Concat(Enumerable.Repeat(start, 64)) + "<pre>" + code + "</pre>" + string.Concat(Enumerable.Repeat(end, 64));
        var markdown = HtmlToMarkdown.Convert(html);
        Assert.HasCountLessThan(1_500_000, markdown);
        Assert.HasCount(50_000, markdown.Split('\n').Where(line => line.Contains('a', StringComparison.Ordinal)));
        Assert.HasCountGreaterThan(5, markdown.Split('\n')[^2]);
    }

    [Fact]
    public void NestedContainers_TheMarkersOfALargeDocumentAreLimitedToFourTimesTheText()
    {
        var code = string.Concat(Enumerable.Repeat("a\n", 400_000));
        var html = string.Concat(Enumerable.Repeat("<ul><li>", 64)) + "<pre>" + code + "</pre>";
        var markdown = HtmlToMarkdown.Convert(html);
        Assert.HasCountLessThan(8 * html.Length, markdown);

        // 10 levels of 2 characters are less than 4 times the 6 characters of each line
        var lines = string.Concat(Enumerable.Repeat("abcde\n", 100_000));
        var nestedCode = HtmlToMarkdown.Convert(string.Concat(Enumerable.Repeat("<ul><li>", 10)) + "<pre>" + lines + "</pre>");
        Assert.Equal(new string(' ', 20) + "abcde", nestedCode.Split('\n')[1]);
    }

    [Fact]
    public void NestedContainers_TheDeepestOnesAreWrittenInTheLastLevel()
    {
        // 4 levels of 9 characters for each of the 50,000 lines are over the limit, which is 1,000,000 characters
        var code = string.Concat(Enumerable.Repeat("a\n", 50_000));
        var html = string.Concat(Enumerable.Repeat("<ol start=\"999000\"><li>", 10)) + "<p>b</p><pre>" + code + "</pre>" + string.Concat(Enumerable.Repeat("</li></ol>", 10)) + "<ul><li>c<ul><li>d</li></ul></li></ul>";
        var lines = HtmlToMarkdown.Convert(html).Split('\n');
        var level = lines[0].Split("999000. ").Length - 1;
        Assert.True(level is > 1 and < 10, $"Level: {level}");
        Assert.Equal(string.Concat(Enumerable.Repeat("999000. ", level)) + "b", lines[0]);
        Assert.Equal(new string(' ', level * 8) + "a", lines[3]);
        Assert.Equal("  - d", lines[^1]);
    }

    [Fact]
    public void Tables_TheEmptyCellsOfADocumentAreLimited()
    {
        // The short rows of each table need 90,000 empty cells: the ones of the first 5 tables are completed
        var row = "<tr>" + string.Concat(Enumerable.Repeat("<td>a", 300));
        var html = string.Concat(Enumerable.Repeat($"<table>{row}{string.Concat(Enumerable.Repeat("<tr><td>b", 301))}</table>", 20));
        var tables = HtmlToMarkdown.Convert(html).Split("\n\n");
        Assert.HasCount(20, tables);
        for (var i = 0; i < tables.Length; i++)
        {
            Assert.All(tables[i].Split('\n')[2..], line => Assert.Equal(i < 5 ? 301 : 2, line.Count(c => c is '|')));
        }
    }

    [Fact]
    public void TableSpans_TheEmptyCellsOfADocumentAreLimited()
    {
        // The spans of each table add 99,900 cells: the ones of the tables after the fifth are ignored
        var table = "<table>" + string.Concat(Enumerable.Repeat("<tr><td colspan=\"1000\">a</td></tr>", 100)) + "</table>";
        var html = string.Concat(Enumerable.Repeat(table, 20));
        foreach (var spanHandling in new[] { TableSpanHandling.EmptyCells, TableSpanHandling.Duplicate })
        {
            var tables = HtmlToMarkdown.Convert(html, new() { TableSpanHandling = spanHandling }).Split("\n\n");
            Assert.HasCount(20, tables);
            Assert.All(tables[..5], text => Assert.Equal(1001, text.Split('\n')[^1].Count(c => c is '|')));
            Assert.All(tables[6..], text => Assert.Equal("| a |", text.Split('\n')[^1]));
        }
    }
}
