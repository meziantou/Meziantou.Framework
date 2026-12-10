using System.Net;
using Meziantou.Framework.SyntaxHighlighting.Engine;
using Meziantou.Framework.SyntaxHighlighting.Languages;

namespace Meziantou.Framework.SyntaxHighlighting.Tests;

public class HighlighterTests
{
    [Fact]
    public void ReadmeExample_Highlight()
    {
        #region SyntaxHighlighter_Highlight
        var html = SyntaxHighlighter.Highlight(
            "public class MyClass { }",
            "csharp");

        Assert.Equal("""<span class="hljs-keyword">public</span> <span class="hljs-keyword">class</span> <span class="hljs-title">MyClass</span> { }""", html);
        #endregion
    }

    [Fact]
    public void ReadmeExample_ClassPrefix()
    {
        #region SyntaxHighlighter_ClassPrefix
        var html = SyntaxHighlighter.Highlight(
            "public class MyClass { }",
            "csharp",
            new HighlightOptions { ClassPrefix = "syntax-" });

        Assert.Equal("""<span class="syntax-keyword">public</span> <span class="syntax-keyword">class</span> <span class="syntax-title">MyClass</span> { }""", html);
        #endregion
    }

    [Fact]
    public void ReadmeExample_IgnoreIllegals()
    {
        #region SyntaxHighlighter_IgnoreIllegals
        var code = """{"a": 1};""";
        var html = SyntaxHighlighter.Highlight(code, "json", new HighlightOptions { IgnoreIllegals = false });
        Assert.Equal("{&quot;a&quot;: 1};", html);
        #endregion
    }

    [Fact]
    public void ReadmeExample_MatchTimeout()
    {
        #region SyntaxHighlighter_MatchTimeout
        var code = "public class MyClass { }";
        var language = "csharp";
        var html = SyntaxHighlighter.Highlight(code, language, new HighlightOptions { MatchTimeout = TimeSpan.FromSeconds(1) });
        #endregion

        Assert.Equal(SyntaxHighlighter.Highlight(code, language), html);
    }

    [Fact]
    public void ReadmeExample_TryHighlight()
    {
        #region SyntaxHighlighter_TryHighlight
        var code = "<b>Hello</b>";
        var language = "not-a-language";
        if (!SyntaxHighlighter.TryHighlight(code, language, out var html))
        {
            html = WebUtility.HtmlEncode(code); // render it as plain text
        }

        Assert.Equal("&lt;b&gt;Hello&lt;/b&gt;", html);
        #endregion
    }

    [Fact]
    public void DocumentationExample_HtmlPage()
    {
        #region SyntaxHighlighter_HtmlPage
        var code = """var tag = "<b>";""";
        var html = $"""<pre><code class="hljs language-csharp">{SyntaxHighlighter.Highlight(code, "csharp")}</code></pre>""";

        Assert.Equal("""<pre><code class="hljs language-csharp"><span class="hljs-keyword">var</span> tag = <span class="hljs-string">&quot;&lt;b&gt;&quot;</span>;</code></pre>""", html);
        #endregion
    }

    [Fact]
    public void DocumentationExample_ScopeClasses()
    {
        #region SyntaxHighlighter_ScopeClasses
        var html = SyntaxHighlighter.Highlight("function add(a, b) { return a + b; }", "javascript");

        Assert.Equal("""<span class="hljs-keyword">function</span> <span class="hljs-title function_">add</span>(<span class="hljs-params">a, b</span>) { <span class="hljs-keyword">return</span> a + b; }""", html);
        #endregion
    }

    [Fact]
    public void DocumentationExample_EmbeddedLanguage()
    {
        #region SyntaxHighlighter_EmbeddedLanguage
        var html = SyntaxHighlighter.Highlight("<style>p { color: red }</style>", "html");

        Assert.Equal("""<span class="hljs-tag">&lt;<span class="hljs-name">style</span>&gt;</span><span class="language-css"><span class="hljs-selector-tag">p</span> { <span class="hljs-attribute">color</span>: red }</span><span class="hljs-tag">&lt;/<span class="hljs-name">style</span>&gt;</span>""", html);
        #endregion
    }

    [Fact]
    public void DocumentationExample_IsSupported()
    {
        #region SyntaxHighlighter_IsSupported
        // Identifiers and aliases are case-insensitive
        Assert.True(SyntaxHighlighter.IsSupported("C#"));
        Assert.True(SyntaxHighlighter.IsSupported("cs"));
        Assert.False(SyntaxHighlighter.IsSupported("not-a-language"));

        var languages = SyntaxHighlighter.GetSupportedLanguages();
        Assert.Contains("csharp", languages);
        #endregion
    }

    [Fact]
    public void Highlight()
    {
        AssertHighlighter("csharp",
            """
            public class MyClass { }
            """,
            """
            <span class="hljs-keyword">public</span> <span class="hljs-keyword">class</span> <span class="hljs-title">MyClass</span> { }
            """);
    }

    [Fact]
    public void Highlight_CustomClassPrefix()
    {
        var result = SyntaxHighlighter.Highlight(
            "public class MyClass { }",
            "csharp",
            new HighlightOptions { ClassPrefix = "syntax-" });

        Assert.Equal(
            """<span class="syntax-keyword">public</span> <span class="syntax-keyword">class</span> <span class="syntax-title">MyClass</span> { }""",
            result);
    }

    [Fact]
    public void Highlight_DifferentOptions_DoNotCrossContaminate()
    {
        const string Code = "public class C { }";

        var defaultResult = SyntaxHighlighter.Highlight(Code, "csharp");
        var customResult = SyntaxHighlighter.Highlight(Code, "csharp", new HighlightOptions { ClassPrefix = "x-" });
        var defaultResult2 = SyntaxHighlighter.Highlight(Code, "csharp");

        Assert.Contains("hljs-keyword", defaultResult);
        Assert.DoesNotContain("x-keyword", defaultResult);
        Assert.Contains("x-keyword", customResult);
        Assert.DoesNotContain("hljs-keyword", customResult);
        Assert.Equal(defaultResult, defaultResult2);
    }

    [Fact]
    public void Highlight_NullText_ThrowsArgumentNullException()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => SyntaxHighlighter.Highlight(text: null!, "csharp"));

        Assert.Equal("text", exception.ParamName);
    }

    [Fact]
    public void Highlight_NullLanguage_ThrowsArgumentNullException()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => SyntaxHighlighter.Highlight("class C { }", language: null!));

        Assert.Equal("language", exception.ParamName);
    }

    [Fact]
    public void Highlight_UnknownLanguage_ThrowsNotSupportedException()
    {
        Assert.Throws<NotSupportedException>(() => SyntaxHighlighter.Highlight("class C { }", "not-a-language"));
    }

    [Fact]
    public void Highlight_EmptyText_ReturnsEmptyString()
    {
        Assert.Empty(SyntaxHighlighter.Highlight("", "csharp"));
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("cs")]
    [InlineData("c#")]
    [InlineData("CSharp")]
    [InlineData("C#")]
    [InlineData("YAML")]
    [InlineData("rs")]
    [InlineData("golang")]
    [InlineData("py")]
    [InlineData("h")]
    [InlineData("patch")]
    [InlineData("txt")]
    [InlineData("Swift")]
    [InlineData("obj-c++")]
    [InlineData("Dart")]
    [InlineData("exs")]
    [InlineData("erl")]
    [InlineData("hs")]
    [InlineData("edn")]
    [InlineData("jl")]
    [InlineData("jsp")]
    [InlineData("kts")]
    [InlineData("console")]
    [InlineData("mk")]
    [InlineData("proto")]
    [InlineData("properties")]
    [InlineData("terraform")]
    [InlineData("tfvars")]
    [InlineData("rb")]
    [InlineData("pm")]
    [InlineData("pluto")]
    [InlineData("R")]
    [InlineData("ml")]
    [InlineData("cmake.in")]
    [InlineData("pycon")]
    [InlineData("tex")]
    [InlineData("feature")]
    [InlineData("pascal")]
    [InlineData("matlab")]
    [InlineData("postgres")]
    [InlineData("hbs")]
    [InlineData("jinja")]
    [InlineData("craftcms")]
    [InlineData("erb")]
    [InlineData("zon")]
    [InlineData("sol")]
    [InlineData("bicepparam")]
    [InlineData("node-repl")]
    [InlineData("jldoctest")]
    [InlineData("erlang-repl")]
    [InlineData("clojure-repl")]
    [InlineData("ino")]
    [InlineData("vbs")]
    [InlineData("vbscript-html")]
    [InlineData("wat")]
    [InlineData("ll")]
    [InlineData("arm")]
    [InlineData("frag")]
    [InlineData("sv")]
    [InlineData("vhd")]
    [InlineData("HAML")]
    [InlineData("vue")]
    [InlineData("Svelte")]
    [InlineData("nims")]
    [InlineData("cr")]
    [InlineData("d")]
    [InlineData("tk")]
    [InlineData("coffee")]
    [InlineData("f90")]
    [InlineData("scm")]
    [InlineData("elisp")]
    [InlineData("elm")]
    [InlineData("prolog")]
    [InlineData("nixos")]
    [InlineData("htaccess")]
    [InlineData("vimscript")]
    [InlineData("gawk")]
    [InlineData("pp")]
    [InlineData("thrift")]
    [InlineData("zone")]
    [InlineData("adoc")]
    [InlineData("toml")]
    [InlineData("mmd")]
    [InlineData("kusto")]
    public void IsSupported_KnownLanguage_ReturnsTrue(string language)
    {
        Assert.True(SyntaxHighlighter.IsSupported(language));
    }

    [Theory]
    [InlineData("not-a-language")]
    [InlineData("")]
    [InlineData("cobol")]
    public void IsSupported_UnknownLanguage_ReturnsFalse(string language)
    {
        Assert.False(SyntaxHighlighter.IsSupported(language));
    }

    [Fact]
    public void IsSupported_Null_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => SyntaxHighlighter.IsSupported(null!));
    }

    [Fact]
    public void TryHighlight_KnownLanguage_ReturnsTrueAndMarkup()
    {
        Assert.True(SyntaxHighlighter.TryHighlight("class C { }", "csharp", out var html));
        Assert.Equal("""<span class="hljs-keyword">class</span> <span class="hljs-title">C</span> { }""", html);
    }

    [Fact]
    public void TryHighlight_UnknownLanguage_ReturnsFalse()
    {
        Assert.False(SyntaxHighlighter.TryHighlight("class C { }", "not-a-language", out var html));
        Assert.Null(html);
    }

    [Fact]
    public void TryHighlight_HonoursOptions()
    {
        Assert.True(SyntaxHighlighter.TryHighlight("class C { }", "csharp", out var html, new HighlightOptions { ClassPrefix = "x-" }));
        Assert.Contains("x-keyword", html);
    }

    [Fact]
    public void GetSupportedLanguages_HasNoDuplicates()
    {
        var duplicates = SyntaxHighlighter.GetSupportedLanguages()
            .GroupBy(language => language, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key);

        Assert.Empty(duplicates);
    }

    /// <summary>
    /// Ties the advertised list to reality: every identifier the registry reports must actually
    /// resolve to a grammar that can highlight, so the list cannot drift from what works.
    /// </summary>
    [Fact]
    public void GetSupportedLanguages_EveryEntryCanHighlight()
    {
        foreach (var language in SyntaxHighlighter.GetSupportedLanguages())
        {
            Assert.True(SyntaxHighlighter.IsSupported(language));
            Assert.True(SyntaxHighlighter.TryHighlight("x = 1", language, out var html));
            Assert.NotNull(html);
        }
    }
    [Fact]
    public void Highlight_ClassPrefix_AppliesToTieredScopesButNotToSubLanguages()
    {
        var options = new HighlightOptions { ClassPrefix = "x-" };

        Assert.Equal(
            """<span class="x-keyword">class</span> <span class="x-title class_">A</span> {}""",
            SyntaxHighlighter.Highlight("class A {}", "typescript", options));
        Assert.Contains("""<span class="language-css">""", SyntaxHighlighter.Highlight("<style>a { color: red; }</style>", "html", options), ignoreCase: false);
    }

    [Fact]
    public void HighlightOptions_NullClassPrefix_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new HighlightOptions { ClassPrefix = null! });
    }

    [Theory]
    [InlineData("x\" onmouseover=\"alert(1)")]
    [InlineData("a b")]
    [InlineData("é")]
    public void HighlightOptions_InvalidClassPrefix_ThrowsArgumentException(string prefix)
    {
        Assert.Throws<ArgumentException>(() => new HighlightOptions { ClassPrefix = prefix });
    }

    [Fact]
    public void HighlightOptions_EmptyClassPrefix_IsAllowed()
    {
        Assert.Equal("""<span class="keyword">class</span> <span class="title">C</span> { }""", SyntaxHighlighter.Highlight("class C { }", "csharp", new HighlightOptions { ClassPrefix = "" }));
    }

    [Fact]
    public void Highlight_IllegalLexeme_IsEmittedAsTextByDefault()
    {
        Assert.Equal(
            """<span class="hljs-punctuation">{</span><span class="hljs-attr">&quot;a&quot;</span><span class="hljs-punctuation">:</span> <span class="hljs-number">1</span><span class="hljs-punctuation">}</span>;""",
            SyntaxHighlighter.Highlight("{\"a\": 1};", "json"));
    }

    [Fact]
    public void Highlight_IgnoreIllegalsFalse_IllegalLexemeReturnsPlainText()
    {
        Assert.Equal("{&quot;a&quot;: 1};", SyntaxHighlighter.Highlight("{\"a\": 1};", "json", new HighlightOptions { IgnoreIllegals = false }));
    }

    [Fact]
    public void Highlight_IgnoreIllegalsFalse_SubLanguagesStillIgnoreIllegals()
    {
        Assert.Equal(
            "<span class=\"hljs-keyword\">const</span> s = css`<span class=\"language-css\">\n  $primary: red;\n  <span class=\"hljs-selector-class\">.btn</span> { <span class=\"hljs-attribute\">color</span>: red; }\n`</span>;",
            SyntaxHighlighter.Highlight("const s = css`\n  $primary: red;\n  .btn { color: red; }\n`;", "javascript", new HighlightOptions { IgnoreIllegals = false }));
    }

    [Fact]
    public void Highlight_SubLanguage_ResumesInTheStateThePreviousFragmentEndedIn()
    {
        // The markup after `${u}` is still inside the attribute and the tag.
        Assert.Equal(
            """<span class="hljs-keyword">const</span> h = html`<span class="language-xml"><span class="hljs-tag">&lt;<span class="hljs-name">a</span> <span class="hljs-attr">href</span>=<span class="hljs-string">&quot;</span></span></span><span class="hljs-subst">${u}</span><span class="language-xml"><span class="hljs-tag"><span class="hljs-string">&quot;</span> <span class="hljs-attr">class</span>=<span class="hljs-string">&quot;c&quot;</span>&gt;</span>t<span class="hljs-tag">&lt;/<span class="hljs-name">a</span>&gt;</span>`</span>;""",
            SyntaxHighlighter.Highlight("const h = html`<a href=\"${u}\" class=\"c\">t</a>`;", "javascript"));
    }

    [Theory]
    [InlineData("csharp", "// comment\nvar x = 1;\n#region A\n")]
    [InlineData("dockerfile", "FROM x\nRUN echo a \\\n  b\n")]
    [InlineData("http", "GET / HTTP/1.1\nHost: x")]
    [InlineData("markdown", "    code\n\ntext *em*\n\n# Heading")]
    [InlineData("php", "<?php\n$a = <<<EOT\nhi\nEOT;\n")]
    [InlineData("yaml", "items:\n  - a\n")]
    public void Highlight_CrLfLineEndings_HighlightLikeLfLineEndings(string language, string code)
    {
        var lf = SyntaxHighlighter.Highlight(code, language);
        var crlf = SyntaxHighlighter.Highlight(code.ReplaceLineEndings("\r\n"), language);

        Assert.Equal(lf.ReplaceLineEndings("\r\n"), crlf);
    }

    [Fact]
    public void Highlight_MixedLineEndings_ArePreserved()
    {
        Assert.Equal(
            "<span class=\"hljs-attr\">a:</span> <span class=\"hljs-number\">1</span>\r\n<span class=\"hljs-attr\">b:</span> <span class=\"hljs-number\">2</span>\n<span class=\"hljs-attr\">c:</span> <span class=\"hljs-number\">3</span>\r\n\r",
            SyntaxHighlighter.Highlight("a: 1\r\nb: 2\nc: 3\r\n\r", "yaml"));
    }

    [Fact]
    public void Highlight_ByteOrderMark_IsKeptAndDoesNotPreventHighlighting()
    {
        Assert.Equal(
            "\uFEFF<span class=\"hljs-punctuation\">{</span><span class=\"hljs-attr\">&quot;a&quot;</span><span class=\"hljs-punctuation\">:</span> <span class=\"hljs-number\">1</span><span class=\"hljs-punctuation\">}</span>",
            SyntaxHighlighter.Highlight("\uFEFF{\"a\": 1}", "json", new HighlightOptions { IgnoreIllegals = false }));
    }

    [Fact]
    public void Highlight_MixedLineEndingsWithLoneCarriageReturns_ArePreserved()
    {
        Assert.Equal(
            "<span class=\"hljs-punctuation\">{</span>\r\n  <span class=\"hljs-attr\">&quot;a&quot;</span><span class=\"hljs-punctuation\">:</span> <span class=\"hljs-punctuation\">[</span><span class=\"hljs-number\">1</span><span class=\"hljs-punctuation\">,</span> <span class=\"hljs-number\">2</span><span class=\"hljs-punctuation\">]</span><span class=\"hljs-punctuation\">,</span>\n  <span class=\"hljs-attr\">&quot;b&quot;</span><span class=\"hljs-punctuation\">:</span> <span class=\"hljs-string\">&quot;x&quot;</span>\r\n\r\r\n<span class=\"hljs-punctuation\">}</span>\n",
            SyntaxHighlighter.Highlight("{\r\n  \"a\": [1, 2],\n  \"b\": \"x\"\r\n\r\r\n}\n", "json"));
    }

    [Fact]
    public void Highlight_CrLfLineEndings_ArePreserved()
    {
        Assert.Equal(
            "<span class=\"hljs-punctuation\">{</span>\r\n  <span class=\"hljs-attr\">&quot;a&quot;</span><span class=\"hljs-punctuation\">:</span> <span class=\"hljs-punctuation\">[</span><span class=\"hljs-number\">1</span><span class=\"hljs-punctuation\">,</span> <span class=\"hljs-number\">2</span><span class=\"hljs-punctuation\">]</span><span class=\"hljs-punctuation\">,</span>\r\n  <span class=\"hljs-attr\">&quot;b&quot;</span><span class=\"hljs-punctuation\">:</span> <span class=\"hljs-string\">&quot;x&quot;</span>\r\n<span class=\"hljs-punctuation\">}</span>\r\n",
            SyntaxHighlighter.Highlight("{\r\n  \"a\": [1, 2],\r\n  \"b\": \"x\"\r\n}\r\n", "json"));
    }

    [Fact]
    public void Highlight_ByteOrderMarkAndCrLfLineEndings_ArePreserved()
    {
        Assert.Equal(
            "\uFEFF<span class=\"hljs-punctuation\">{</span>\r\n  <span class=\"hljs-attr\">&quot;a&quot;</span><span class=\"hljs-punctuation\">:</span> <span class=\"hljs-number\">1</span>\r\n<span class=\"hljs-punctuation\">}</span>\r\n",
            SyntaxHighlighter.Highlight("\uFEFF{\r\n  \"a\": 1\r\n}\r\n", "json", new HighlightOptions { IgnoreIllegals = false }));
    }

    [Fact]
    public void Highlight_SurrogatePairSplitByATokenAndCrLfLineEndings_KeepsThePairInTheToken()
    {
        // `?.` and `$.` match the high surrogate alone, so the low surrogate is moved before the closing tag.
        Assert.Equal(
            "a = <span class=\"hljs-string\">?\U0001F600</span>\r\nb = <span class=\"hljs-variable\">$\U0001F600</span>\r\n",
            SyntaxHighlighter.Highlight("a = ?\U0001F600\r\nb = $\U0001F600\r\n", "ruby"));
    }

    [Fact]
    public void Highlight_LargeInputWithCrLfLineEndings_IsComplete()
    {
        // The HTML is about four times as long as the 1.1 MB input, so the buffer of the emitter grows several times.
        const int Count = 50_000;
        const string Number = "1234567890123456789";
        var code = "[" + string.Join(",\r\n", Enumerable.Repeat(Number, Count)) + "]";

        var html = SyntaxHighlighter.Highlight(code, "json");

        Assert.HasCountGreaterThan(1_000_000, code);
        Assert.Equal(
            "<span class=\"hljs-punctuation\">[</span>" + string.Join("<span class=\"hljs-punctuation\">,</span>\r\n", Enumerable.Repeat("<span class=\"hljs-number\">" + Number + "</span>", Count)) + "<span class=\"hljs-punctuation\">]</span>",
            html);
    }

    [Fact]
    public void Highlight_MatchTimeout_HighlightsLikeTheDefault()
    {
        const string Code = "<style>a { color: red; }</style><script>var x = 1;</script>";

        Assert.Equal(SyntaxHighlighter.Highlight(Code, "html"), SyntaxHighlighter.Highlight(Code, "html", new HighlightOptions { MatchTimeout = TimeSpan.FromSeconds(30) }));
    }

    [Fact]
    public void LanguageRegistry_CustomMatchTimeout_CompilesTheGrammarOnce()
    {
        var timeout = TimeSpan.FromSeconds(3);

        var grammar = LanguageRegistry.Get("csharp", timeout);

        Assert.Same(grammar, LanguageRegistry.Get("cs", timeout));
        Assert.NotSame(LanguageRegistry.Get("csharp"), grammar);
        Assert.Equal(timeout, grammar.BeginRegexes().First().MatchTimeout);
    }

    // Only the grammars of the last few timeouts are kept. The test evicts the grammars of the other tests' timeouts, so it
    // must not run next to them.
    [Fact(DisableParallelization = true)]
    public void LanguageRegistry_ManyMatchTimeouts_KeepsOnlyTheLastOnes()
    {
        var first = LanguageRegistry.Get("json", TimeSpan.FromMilliseconds(1_000_001));
        for (var i = 2; i <= 10; i++)
        {
            LanguageRegistry.Get("json", TimeSpan.FromMilliseconds(1_000_000 + i));
        }

        var last = TimeSpan.FromMilliseconds(1_000_010);
        Assert.Same(LanguageRegistry.Get("json", last), LanguageRegistry.Get("json", last));
        Assert.NotSame(first, LanguageRegistry.Get("json", TimeSpan.FromMilliseconds(1_000_001)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(int.MaxValue)]
    public void HighlightOptions_InvalidMatchTimeout_ThrowsArgumentOutOfRangeException(long milliseconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HighlightOptions { MatchTimeout = TimeSpan.FromMilliseconds(milliseconds) });
    }

    [Fact]
    public void Highlight_RegexTimeout_ReturnsPlainText()
    {
        // Catastrophic backtracking: without the timeout this match would never finish.
        var grammar = Compiler.Compile(new Mode { Contains = [new Mode { Scope = "string", Begin = @"^(\w|\w\w)+$" }] }, TimeSpan.FromMilliseconds(100));
        var input = new string('a', 64) + "!<";

        Assert.Equal(new string('a', 64) + "!&lt;", Tokenizer.Highlight(input, grammar, HighlightOptions.Default));
    }

    [Fact]
    public void Highlight_GrammarThatStopsMakingProgress_ReturnsPlainText()
    {
        // A zero-width begin that re-enters itself at the same position forever.
        var looping = new Mode { Scope = "keyword", Begin = "(?=a)" };
        looping.Contains = [looping];
        var grammar = Compiler.Compile(new Mode { Contains = [looping] });

        Assert.Equal("a&amp;b", Tokenizer.Highlight("a&b", grammar, HighlightOptions.Default));
    }

    // highlight.js tests `input.indexOf("</" + name, after) !== -1`: a prefix match, so <a> is closed by </abbr>.
    [Theory]
    [InlineData("<a> </abbr>", "a", 3, true)]
    [InlineData("<a> </a>", "a", 3, true)]
    [InlineData("</a> <a>", "a", 5, false)]
    [InlineData("<a> </b>", "a", 3, false)]
    [InlineData("<ab> </a>", "ab", 4, false)]
    [InlineData("<My.Tag> </My.Tag>", "My.Tag", 8, true)]
    public void ClosingTagIndex_MatchesHighlightJsPrefixSemantics(string input, string name, int position, bool expected)
    {
        Assert.Equal(expected, new BeginGuards.ClosingTagIndex(input).HasClosingTagAtOrAfter(name, position));
    }

    [Fact]
    public void ClosingTagIndex_NameLongerThanTheIndexedDepth_FallsBackToScanning()
    {
        var name = new string('a', 300);
        var input = "<" + name + "> </" + name + "b>";

        Assert.True(new BeginGuards.ClosingTagIndex(input).HasClosingTagAtOrAfter(name, name.Length + 2));
        Assert.False(new BeginGuards.ClosingTagIndex(input).HasClosingTagAtOrAfter(name + "c", name.Length + 2));
    }

    [Fact]
    public void Compile_BeginPartsWithNamedGroup_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => Compiler.Compile(new Mode { Contains = [new Mode { BeginParts = ["(?<name>a)", "b"], BeginScope = new Dictionary<int, string> { [1] = "keyword" } }] }));
    }

    [Fact]
    public void Compile_ExcludeBeginWithReturnBegin_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => Compiler.Compile(new Mode { Contains = [new Mode { Begin = "a", ExcludeBegin = true, ReturnBegin = true }] }));
    }

    [Fact]
    public void Compile_RestartsSubLanguageWithoutSubLanguage_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => Compiler.Compile(new Mode { Contains = [new Mode { Begin = "a", End = "b", RestartsSubLanguage = true }] }));
    }

    [Fact]
    public void Compile_RestartsSubLanguageWithSubLanguage_Compiles()
    {
        var grammar = Compiler.Compile(new Mode { Contains = [new Mode { Begin = "<", End = ">", SubLanguage = "json", RestartsSubLanguage = true }] });

        Assert.Equal("<span class=\"language-json\">&lt;<span class=\"hljs-number\">1</span>&gt;</span>", Tokenizer.Highlight("<1>", grammar, HighlightOptions.Default));
    }

    [Fact]
    public void Compile_BeginLiteralsWithBeginKeywords_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => Compiler.Compile(new Mode { Contains = [new Mode { BeginKeywords = ["a"], BeginLiterals = ["a"] }] }));
    }

    [Fact]
    public void Compile_EmptyBeginLiteral_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => Compiler.Compile(new Mode { Contains = [new Mode { Begin = "a", BeginLiterals = [""] }] }));
    }

    [Fact]
    public void Highlight_BeginLiteralWherePatternDoesNotMatch_TriesTheNextOne()
    {
        // The lookbehind sees the characters before the literal: the first `ab` is rejected.
        var grammar = Compiler.Compile(new Mode { Contains = [new Mode { Scope = "keyword", Begin = "(?<!x)ab", BeginLiterals = ["ab"] }] });

        Assert.Equal("xab <span class=\"hljs-keyword\">ab</span>", Tokenizer.Highlight("xab ab", grammar, HighlightOptions.Default));
    }

    [Theory]
    [InlineData("xml", "<!-- HAC\u212A: x -->")]
    [InlineData("xml", "<!-- hac\u212A: x -->")]
    [InlineData("css", "/* ToDo: x */")]
    [InlineData("sql", "-- fixme: x")]
    public void Highlight_CaseInsensitiveGrammar_FindsDocTagsInAnyCase(string language, string text)
    {
        Assert.Contains("hljs-doctag", SyntaxHighlighter.Highlight(text, language), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("xml", "<!-- f\u0131xme: x -->")]
    [InlineData("xml", "<!-- F\u0130XME: x -->")]
    [InlineData("csharp", "// todo: x")]
    [InlineData("csharp", "// HAC\u212A: x")]
    public void Highlight_TextThatIsNotADocTag_HasNoDocTag(string language, string text)
    {
        Assert.DoesNotContain("hljs-doctag", SyntaxHighlighter.Highlight(text, language), StringComparison.Ordinal);
    }

    // The tokenizer only runs the begin pattern of a mode with BeginLiterals where a literal starts: the output must be the
    // one of the begin pattern alone, in every grammar, case-sensitive or not.
    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Highlight_BeginLiterals_GiveTheOutputOfTheBeginPatternAlone()
    {
        string[] fragments =
        [
            " ", "  ", "\n", "\r\n", "\t", "x", "a1", "word", "TODO", "todo", ":", " : ",
            "TODO:", "todo:", "ToDo:", "FIXME:", "fixme:", "f\u0131xme:", "F\u0130XME:", "FIXM\u0130:", "NOTE:", "note:", "BUG:", "bUg:",
            "OPTIMIZE:", "opt\u0131m\u0131ze:", "HACK:", "hack:", "HAC\u212A:", "hac\u212A:", "\u212A", "XXX:", "xXx:", "XX:", "TODO :", "TODOS:",
            "//", "/*", "*/", "#", "--", "<!--", "-->", "'", "REM ", ";", "%", "{#", "#}", "<#", "#>", "(*", "*)", "{-", "-}", "\"", "<", ">", "</a>", "<a>",
            "\u017F", "\u0131", "\u0130", "\u00E9", "\U0001F600",
        ];

        var random = new Random(20261209);
        var docTags = 0;
        foreach (var grammar in SyntaxHighlighter.GetSupportedLanguages().Select(LanguageRegistry.Get).Distinct())
        {
            var withoutLiterals = Compiler.Compile(grammar.Source);
            RemoveBeginLiterals(withoutLiterals);
            for (var i = 0; i < 40; i++)
            {
                var text = new StringBuilder();
                var count = random.Next(1, 80);
                for (var j = 0; j < count; j++)
                {
                    text.Append(fragments[random.Next(fragments.Length)]);
                }

                var options = new HighlightOptions { IgnoreIllegals = i % 2 is 0 };
                var expected = Tokenizer.Highlight(text.ToString(), withoutLiterals, options);
                var actual = Tokenizer.Highlight(text.ToString(), grammar, options);
                Assert.Equal(expected, actual);
                if (actual.Contains("hljs-doctag", StringComparison.Ordinal))
                {
                    docTags++;
                }
            }
        }

        // The texts must contain doc tags, or the comparison would not exercise the literals.
        Assert.True(docTags > 100, $"Only {docTags} outputs contain a doc tag");

        static void RemoveBeginLiterals(CompiledMode root)
        {
            var visited = new HashSet<CompiledMode>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<CompiledMode>();
            pending.Push(root);
            while (pending.TryPop(out var mode))
            {
                if (!visited.Add(mode))
                    continue;

                mode.BeginLiterals = null;
                mode.BeginAtStartRe = null;
                foreach (var child in mode.Contains)
                {
                    pending.Push(child);
                }

                if (mode.Starts is not null)
                {
                    pending.Push(mode.Starts);
                }
            }
        }
    }

    [Fact]
    public void GetSupportedLanguages_CoversEveryGrammar()
    {
        var grammars = SyntaxHighlighter.GetSupportedLanguages().Select(LanguageRegistry.Get).Distinct(ReferenceEqualityComparer.Instance).Count();

        Assert.Equal(GetGrammarIdentifiers().Length, grammars);
        Assert.All(GetGrammarIdentifiers(), language => Assert.True(SyntaxHighlighter.IsSupported(language)));
    }
}

file static class CompiledModeExtensions
{
    public static IEnumerable<System.Text.RegularExpressions.Regex> BeginRegexes(this CompiledMode mode) => mode.Contains.Select(child => child.BeginRe).OfType<System.Text.RegularExpressions.Regex>();
}
