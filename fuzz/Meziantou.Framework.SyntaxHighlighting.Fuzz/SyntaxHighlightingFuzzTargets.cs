using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.SyntaxHighlighting.Engine;
using Meziantou.Framework.SyntaxHighlighting.Languages;
using Meziantou.Framework.SyntaxHighlighting.Languages.Common;

namespace Meziantou.Framework.SyntaxHighlighting.Fuzz;

/// <summary>
/// The highlighter never throws for the content of a text, and its output is safe HTML: the only markup is the
/// emitter's own <c>&lt;span class="..."&gt;</c> and <c>&lt;/span&gt;</c> tags, balanced, never between the two halves of
/// a surrogate pair, and everything else is the input with <c>&amp; &lt; &gt; " '</c> escaped, so that removing the tags
/// and decoding the five entities gives the input back. The match timeout is left infinite: catastrophic backtracking
/// is a bug, which the fuzzer reports as a timeout. A large finite timeout, which compiles every regex again, gives the
/// same output; the language names are case-insensitive; and the class prefix only changes the first class of the tags.
/// </summary>
public static partial class SyntaxHighlightingFuzzTargets
{
    // Every identifier and alias; an alias highlights like its grammar, so the grammars are reached by several selectors
    private static readonly string[] Languages = [.. SyntaxHighlighter.GetSupportedLanguages()];

    private static readonly string[] ClassPrefixes = ["hljs-", "", "x_-9"];

    // Far longer than any match takes, so that it never expires: the output must be the one of the infinite timeout.
    // The library caches the grammars compiled for a timeout, so a single finite value compiles each grammar only once.
    private static readonly HighlightOptions[] FiniteTimeoutOptions =
    [
        new() { IgnoreIllegals = false, MatchTimeout = TimeSpan.FromSeconds(10) },
        new() { IgnoreIllegals = true, MatchTimeout = TimeSpan.FromSeconds(10) },
    ];

    private static readonly HighlightOptions[] DefaultOptions =
    [
        new() { IgnoreIllegals = false },
        new() { IgnoreIllegals = true },
    ];

    private static readonly string[] Tokens =
    [
        "<", ">", "&", "\"", "'", "`", "/", "\\", "{", "}", "(", ")", "[", "]", "@", "#", "$", "%", "^", "*", "-", "=", "+", ":", ";", ",", ".", "~", "|", "!", "?", " ", "\t", "\n", "\r\n",
        "//", "/*", "*/", "<!--", "-->", "\"\"\"", "'''", "```", "${", "#{", "{{", "}}", "{%", "%}", "<%", "%>", "<?", "?>", "<![CDATA[", "]]>", "</", "/>", "=>", "->", "::", "...", "--", "#!",
        "&amp;", "&lt;", "</span>", "<span class=\"", "<script>", "</script>", "<style>", "</style>",
        "if", "else", "for", "while", "return", "function", "def", "class", "end", "let", "var", "const", "true", "false", "null", "nil", "SELECT", "FROM", "WHERE", "import", "#include", "package",
        "<<'EOF'\n", "<<\"EOF\"\n", "<<\\EOF\n", "<<~EOF\n", "<<-EOF\n", "\nEOF\n", "$'", "@$\"", "$@\"", "?\"", "'\"'", "#=", "=#", "qq[", "q{", "s{", "y(", "\n__END__\n", "\n__DATA__\n", "=cut", "::", "\\\\", "\\*", "**", "__", "***", "\n\n", "<<:", "|\n", ">-\n",
        "@functions {", "@code {", "@if (", "<?php", "<?=", "{% verbatim %}", "{% endverbatim %}", "<A<T> x={", "</A>", "#error ", "0x", "_0", "1_000", "t\"",
        "TODO:", "FIXME:", "ToDo:", "note:", "hac\u212A:", "f\u0131xme:", "\u212A", "css`", "html`", "gql`", "](", "][", "](http://", "Get-", "ConvertTo-", "rb'''",
        "0x1F", "1e10", "3.14", "\u00E9", "\u4E2D", "\U0001F600", "\u2028", "\uFEFF", "\uD800",
    ];

    // Snippets of several families of languages: each language starts from one of them
    private static readonly string[] Snippets =
    [
        "using System;\nnamespace N { /* block */ public sealed class C<T> : I where T : new() { private int _x = 0x1F; // line\n    public string M(int a) => $\"v={a}\" + @\"x\"\"y\" + 'c'; }\n}\n#if DEBUG\n#endif\n",
        "const f = async (a, b = 2) => { let s = `t ${a + b}`; return /re[a-z]+\\//gi.test(s) ? 1e3 : null; }; // x\nclass A extends B { #p = 1; static m() { return <div className=\"x\">{y}</div>; } }\nconst s = styled.css`p { margin: 0 }` + html`<b>${s}</b>`; //   TODO: gql`{ id }`\n",
        "<!DOCTYPE html>\n<html lang=\"en\"><head><style>body { color: #fff; } a:hover::after { content: \"\\201C\"; }</style><script>var x = '<\\/script>' && 1 < 2;</script></head>\n<body><!-- c --><p class=a data-x='y'>&amp; &lt;</p><![CDATA[x]]><br/></body></html>\n",
        "#!/bin/bash\nset -euo pipefail\nfor f in *.txt; do echo \"${f%.txt} $(date +%s)\" | grep -E '^a' >> out.log; done\nif [[ -n $X && $# -gt 0 ]]; then exit 1; fi\ncat <<EOF\nheredoc $HOME `pwd`\nEOF\n",
        "SELECT a.id, COUNT(*) AS n FROM dbo.[t] a LEFT JOIN u ON u.id = a.uid WHERE a.name LIKE 'x''%' AND b <> 3 -- comment\nGROUP BY a.id /* block */ ORDER BY n DESC;\nCREATE TABLE t (id INT PRIMARY KEY, s VARCHAR(10) DEFAULT N'x');\n",
        "{\"a\": [1, 2.5e-3, true, null, \"s\\u00e9\\n\\\"\"], \"b\": {\"c\": -0, \"d\": {}}, \"e\": []}\n",
        "%YAML 1.2\n---\nkey: value # c\nlist:\n  - &a 1\n  - *a\n  - 'q''q'\n  - \"d\\t\"\nblock: |\n  text\nfolded: >-\n  more\n? complex\n: !!str 2001-12-14\n...\n",
        "# Title\n\nSome *em* and **strong** `code` [link](http://x \"t\") ![img](a.png) <b>html</b>\n\n```js\nvar x = 1;\n```\n\n> quote\n- item\n1. num\n\n| a | b |\n|---|---|\n| 1 | 2 |\n",
        "@decorator(1)\ndef f(a: int = 1, *args, **kw) -> str:\n    \"\"\"doc\"\"\"\n    return f'{a!r:>10}' + r'\\d' + b'x' + u'\\N{BULLET}'  # c\nclass C(object): pass\nlambda x: x ** 2\nasync def g(): await h()\n",
        "(defun f (x) \"doc\" (let ((y 1)) (+ x y))) ; c\nlet f x = match x with | Some y -> y | None -> 0 (* c *)\nmain = putStrLn \"hi\" -- c\n{- block -}\n#[derive(Debug)] fn main() { let r = &'a str; println!(\"{}\", r); }\n",
        "\u00E9\u4E2D\U0001F600 \\\U0001F600 $\U0001F600 ?\U0001F600 #\U0001F600 x '\U0001F600' \"\u2028\" \t\r\n<>&\"' \uD800 x \uDC00",
        "[section]\nkey = value ; c\n# c\nmov eax, [ebx+4] ; c\nlabel: jmp label\nserver { listen 80; location / { proxy_pass http://x; } }\nFROM alpine:3\nRUN echo hi && \\\n  ls\n",
        "<?php echo \"<b>$x</b>\"; ?>\n{% if x %}{{ y | upper }}{% endif %}\n<%= @x %>\n@model M\n@{ var a = 1; }\n<template><div :class=\"c\" @click=\"f\">{{ x }}</div></template>\n",
        "@if (x) {\n    <p>You don't</p>\n}\n@functions {\n    // it's }\n    int x = 1_000; char c = '}'; string p = @$\"C:\\{d}\\\";\n}\n<p>@x</p>\n<?php if ($x): // it's ?>\n  <p class=\"a\">don't</p>\n<?= \"b\" ?>\n{% verbatim %}{{ x }}{% endverbatim %}\nreturn <A<B<T>> x={x}>don't</A>;\n#error Don't\n#endif\n",
        "cat <<'EOF' | x\ndon't #{x}\nEOF\necho $'it\\'s' $(( 1 << 2 )) <<< \"x\"\nRUN <<-\"EOF\"\n  it's\n  EOF\nx = <<~'EOS' + <<~EOS\n  #{a}\n  EOS\nNet::HTTP::Get.new(x)\nmy $q = qq[a [b] don't] . q{a {b}}; s{a}{b}g; m(a\\)b)i; y/a/b/;\n__END__\nit's\n\n=head1 X\n\n=cut\n",
        "***\n\n# T\n\n*.cs f(**kwargs) snake_case __init__ \\*x\\* ``a ` b`` *a\nb* ***c*** **a *b* c** _d\n\n- e_ * * *\n___\nk: >\n  a\n\n  - it's\nl: |\n\n  x\nm:\n  <<: *n\n/**/ x /** a /* b */ c */ y #= a #= b =# c =# z\nif c = '\"' or ?\" t'{x}' :: it's\nTXT \"a;b\" ; c\n",
        "<!-- ToDo: HAC\u212A: f\u0131xme: XXX: --> /* note: OPTIMIZE: */ // Bug: x\n# todo: HACK: \u212A\n-- fixme: x\n' Note: x\nREM TODO: x\n{# hack: #} <# todo: #> ; FIXME: x\n",
    ];

    private static readonly string[] AsciiDocTokens = ["*", "**", "_", "__", "`", "``", "'", "''", "\\", "\n", "\n\n", " ", "a", "+", ":_", "\u200D"];

    // Functions, and long lines that repeat the start of one
    private static readonly string[] CoffeeScriptTexts =
    [
        "f = (a, b = (1)) -> a\ng (x) => (y) -> x, -> y\n@on 'e', (e)\n  => @h(e)\nh((a) -> (a), (b))\no = {a: (x) -> x, b: -> 1}\n",
        "x = (a, (b)\n(c) ) \r\n\t-> d\n",
        .. ((string[])["=>(", "->(", "=>](", "->](", "(=>", "(->", "](=>", "](->", "=>((", "=>(a) ", ",(a)x.->", "f(a), "]).Select(text => string.Concat(Enumerable.Repeat(text, 200))),
    ];

    private static readonly string[] CoffeeScriptTokens = ["(", ")", "[", "]", "->", "=>", "=", ":", ",", " ", "\n", "\r\n", "\u00A0", "a", ")->", ") =>", "=>(", "->]("];

    private static readonly string[] MainLanguages = ["csharp", "javascript", "typescript", "html", "xml", "bash", "shell", "sql", "json", "yaml", "markdown", "python", "css", "cpp", "php", "ruby", "rust", "go", "java", "powershell"];

    // What follows a list of words in the grammars: nothing, the end of a word, a character that does not continue it, ...
    private static readonly string[] PrefixTreeSuffixes = ["", @"\b", "(?![a-z-])", "$", @"\s*\("];

    private static readonly string[] PrefixTreeTokens = [",", "-", "_", ":", "(", " ", "\n", "%", "a", "ab", "abc", "A", "AB", "border", "-top", "-color", "k", "K", "K", "é", "\U0001F600"];

    private static readonly string[] HighlightClassPrefixTokens = [.. ClassPrefixes.Where(prefix => prefix.Length > 0), "hljs", "language-", "\0"];

    /// <summary>
    /// The input is two bytes that select the language (little endian), a byte of options (<c>IgnoreIllegals</c>, the
    /// class prefix, and in its high bit the comparison with a finite match timeout), then the text.
    /// </summary>
    [FuzzTarget("highlight")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Highlight(byte selectorByte1, byte selectorByte2, byte flags, string text)
    {
        var selector = selectorByte1 | (selectorByte2 << 8);
        var language = Languages[selector % Languages.Length];
        var options = new HighlightOptions
        {
            IgnoreIllegals = (flags & 1) == 0,
            ClassPrefix = ClassPrefixes[((flags & 0x7F) >> 1) % ClassPrefixes.Length],
        };

        var html = SyntaxHighlighter.Highlight(text, language, options);
        CheckHtml(text, html, language);

        if ((flags & 0x80) != 0)
        {
            var reference = options.ClassPrefix == "hljs-" ? html : SyntaxHighlighter.Highlight(text, language, DefaultOptions[options.IgnoreIllegals ? 1 : 0]);
            var timed = SyntaxHighlighter.Highlight(text, language, FiniteTimeoutOptions[options.IgnoreIllegals ? 1 : 0]);
            FuzzAssert.Equal(reference, timed, $"The output for '{language}' with a finite match timeout differs from the output with the infinite one");
        }
    }

    /// <summary>
    /// The closing marks that the highlighter finds for the AsciiDoc spans are the ones of the patterns that read the text from
    /// each opening mark. The input is a byte that selects the order of the searches, then the text.
    /// </summary>
    [FuzzTarget("highlight-asciidoc-spans", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetAsciiDocSpanSeeds))]
    [FuzzDictionary(nameof(AsciiDocTokens))]
    internal static void FindAsciiDocSpans(byte flags, string text)
    {
        var index = new AsciiDocSpanIndex(text);
        var step = (flags >> 1) + 1;
        for (var i = 0; i < text.Length; i++)
        {
            // The searches are most often in the order of the text, but a search can also go back
            var position = (flags & 1) == 0 ? i : (int)((long)i * step % text.Length);
            if (text[position] is '*' or '_')
            {
                if (position + 1 < text.Length && !char.IsWhiteSpace(text[position + 1]))
                {
                    Check(AsciiDocConstrained(), position, index.TryGetConstrainedEnd(position, multiLine: false, out var end), end);
                    Check(AsciiDocMultiLineConstrained(), position, index.TryGetConstrainedEnd(position, multiLine: true, out end), end);
                }

                if (position + 1 < text.Length && text[position + 1] == text[position])
                {
                    Check(AsciiDocMultiLineUnconstrained(), position, index.TryGetMultiLineUnconstrainedEnd(position, out var end), end);
                }
            }
            else if (text[position] is '`')
            {
                Check(AsciiDocQuote(), position, index.TryGetQuoteEnd(position, markLength: 1, out var end), end);
                if (position + 1 < text.Length && text[position + 1] is '`')
                {
                    Check(AsciiDocDoubleQuote(), position, index.TryGetQuoteEnd(position, markLength: 2, out end), end);
                }
            }
        }

        void Check(Regex reference, int position, bool isClosed, int end)
        {
            var match = reference.Match(text, position);
            FuzzAssert.Equal(match.Success ? match.Index + match.Length : -1, isClosed ? end : -1, $"The end of the span at {position} is wrong for {FuzzAssert.Format(reference.ToString())}");
        }
    }

    [GeneratedRegex(@"\G(?<mark>[*_])(?:\S|\S[^\n]*?\S)\k<mark>(?!\w)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex AsciiDocConstrained();

    [GeneratedRegex(@"\G(?<mark>[*_])\S[^\n]*\n(?:[^\n]+\n)*?[^\n]*?\S\k<mark>(?!\w)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex AsciiDocMultiLineConstrained();

    [GeneratedRegex(@"\G(?:\*\*(?![^\n]+?\*\*)(?:(?:\*(?!\*)|\\[^\n]|[^*\n\\])+\n)+(?:\*(?!\*)|\\[^\n]|[^*\n\\])*\*\*|__(?![^\n]+?__)(?:(?:_(?!_)|\\[^\n]|[^_\n\\])+\n)+(?:_(?!_)|\\[^\n]|[^_\n\\])*__)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex AsciiDocMultiLineUnconstrained();

    [GeneratedRegex(@"\G`.+?'", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex AsciiDocQuote();

    [GeneratedRegex(@"\G``.+?''", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex AsciiDocDoubleQuote();

    private static IEnumerable<(string Name, byte[] Data)> GetAsciiDocSpanSeeds()
    {
        string[] texts =
        [
            "*a* _b_ **c** __d__ `e' ``f''", "*a\nb* _c\nd_ **e\nf** __g\nh__", "*a\n\nb* _c\n\nd_ **e\n\nf** __g\n\nh__", "_\\*_\\*_\\* x*", "a:_a:_a:_", "+`a+`b+ '", "`` ``` ''' '",
            "\\__a\n\\__b\nx\\__ y__", "****a\nb** ***c\nd***", "**a\\\nb**", "**\na** __a\n", "*\u200Da*\u200Db* *\u00A0a* _a _ b_c_\n_", "_a\n_ b_\n*",
        ];
        for (var i = 0; i < texts.Length; i++)
        {
            yield return FuzzSeed.FromText("asciidoc-" + i, [0], texts[i]);
            yield return FuzzSeed.FromText("asciidoc-back-" + i, [(byte)(7 + (2 * i))], texts[i]);
        }
    }

    /// <summary>
    /// The parameter lists that the highlighter finds for the CoffeeScript functions are the ones of the pattern that reads the
    /// line from each parenthesis. The input is a byte that selects the order of the searches, then the text.
    /// </summary>
    [FuzzTarget("highlight-coffeescript-parameters", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetCoffeeScriptParametersSeeds))]
    [FuzzDictionary(nameof(CoffeeScriptTokens))]
    internal static void FindCoffeeScriptParameters(byte flags, string text)
    {
        var index = new CoffeeScriptParametersIndex(text);
        var step = (flags >> 1) + 1;
        for (var i = 0; i < text.Length; i++)
        {
            // The searches are most often in the order of the text, but a search can also go back
            var position = (flags & 1) == 0 ? i : (int)((long)i * step % text.Length);
            if (text[position] is '(')
            {
                FuzzAssert.Equal(CoffeeScriptParameters().IsMatch(text, position), index.IsParameterList(position), $"The parameter list at {position} is wrong for {FuzzAssert.Format(text)}");
            }
        }
    }

    [GeneratedRegex(@"\G\(.*\)\s*\B[-=]>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex CoffeeScriptParameters();

    private static IEnumerable<(string Name, byte[] Data)> GetCoffeeScriptParametersSeeds()
    {
        for (var i = 0; i < CoffeeScriptTexts.Length; i++)
        {
            var text = CoffeeScriptTexts[i][..Math.Min(CoffeeScriptTexts[i].Length, 300)];
            yield return FuzzSeed.FromText("coffeescript-" + i, [0], text);
            yield return FuzzSeed.FromText("coffeescript-back-" + i, [(byte)(7 + (2 * i))], text);
        }
    }

    /// <summary>
    /// The input is a byte of options, then either a known language name (when the low bit is 0: two bytes that select
    /// it, little endian, then a byte whose bits change the case of its letters) or a fuzzed name (the text up to a 0
    /// byte), then the text to highlight. <see cref="SyntaxHighlighter.IsSupported"/>, <see cref="SyntaxHighlighter.TryHighlight"/>
    /// and <see cref="SyntaxHighlighter.Highlight"/> agree, and a supported name highlights like the identifier it matches
    /// ignoring the case of ASCII letters (no other character folds to an ASCII one).
    /// </summary>
    [FuzzTarget("highlight-language-name")]
    [FuzzSeedSource(nameof(GetLanguageNameSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(Languages))]
    internal static void HighlightLanguageName(byte flags, ReadOnlySpan<byte> data)
    {
        string name;
        if ((flags & 1) == 0)
        {
            var selector = FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8);
            var caseMask = FuzzReader.ReadByte(ref data);
            name = ChangeCase(Languages[selector % Languages.Length], caseMask);
        }
        else
        {
            name = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        }

        var options = DefaultOptions[(flags >> 1) & 1];
        var text = FuzzText.Decode(data);
        var identifier = Array.Find(Languages, language => EqualsIgnoreAsciiCase(language, name));

        var isSupported = SyntaxHighlighter.IsSupported(name);
        FuzzAssert.Equal(identifier is not null, isSupported, $"IsSupported({FuzzAssert.Format(name)}) is wrong");

        var succeeded = SyntaxHighlighter.TryHighlight(text, name, out var tryHtml, options);
        FuzzAssert.Equal(isSupported, succeeded, $"TryHighlight with {FuzzAssert.Format(name)} disagrees with IsSupported");

        string? html;
        try
        {
            html = SyntaxHighlighter.Highlight(text, name, options);
        }
        catch (NotSupportedException)
        {
            html = null;
        }

        if (identifier is null)
        {
            FuzzAssert.True(html is null, $"Highlight with the unsupported language {FuzzAssert.Format(name)} does not throw a NotSupportedException");
            FuzzAssert.True(tryHtml is null, $"TryHighlight with the unsupported language {FuzzAssert.Format(name)} returns some HTML");
            return;
        }

        FuzzAssert.True(html is not null, $"Highlight with the supported language {FuzzAssert.Format(name)} throws a NotSupportedException");
        FuzzAssert.Equal(html, tryHtml, $"TryHighlight and Highlight with {FuzzAssert.Format(name)} give different outputs");
        FuzzAssert.Equal(SyntaxHighlighter.Highlight(text, identifier, options), html, $"The output for {FuzzAssert.Format(name)} differs from the output for '{identifier}'");
        CheckHtml(text, html, identifier);
    }

    /// <summary>
    /// The input is two bytes that select the language (little endian), a byte of options (<c>IgnoreIllegals</c>), a class
    /// prefix (the text up to a 0 byte), then the text. The prefix is rejected with an <see cref="ArgumentException"/>
    /// exactly when it contains a character other than an ASCII letter, a digit, <c>-</c> or <c>_</c>; an accepted prefix
    /// replaces <c>hljs-</c> at the start of the class attributes and changes nothing else.
    /// </summary>
    [FuzzTarget("highlight-class-prefix")]
    [FuzzSeedSource(nameof(GetClassPrefixSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(HighlightClassPrefixTokens))]
    internal static void HighlightClassPrefix(ReadOnlySpan<byte> data)
    {
        var selector = FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8);
        var flags = FuzzReader.ReadByte(ref data);
        var language = Languages[selector % Languages.Length];
        var prefix = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var text = FuzzText.Decode(data);
        var isValid = prefix.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

        HighlightOptions options;
        try
        {
            options = new HighlightOptions { IgnoreIllegals = (flags & 1) == 0, ClassPrefix = prefix };
        }
        catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException))
        {
            FuzzAssert.False(isValid, $"The class prefix {FuzzAssert.Format(prefix)} is rejected: {ex.Message}");
            return;
        }

        FuzzAssert.True(isValid, $"The class prefix {FuzzAssert.Format(prefix)} is accepted");
        FuzzAssert.Equal(prefix, options.ClassPrefix, "The class prefix is not the one that was set");

        var html = SyntaxHighlighter.Highlight(text, language, options);
        CheckHtml(text, html, language);

        const string DefaultTag = "<span class=\"hljs-";
        var reference = SyntaxHighlighter.Highlight(text, language, DefaultOptions[options.IgnoreIllegals ? 1 : 0]);
        FuzzAssert.Equal(reference.Replace(DefaultTag, "<span class=\"" + prefix, StringComparison.Ordinal), html, $"The class prefix {FuzzAssert.Format(prefix)} changes more than the class names of the output for '{language}'");
    }

    /// <summary>Changes the case of the ASCII letters of a name whose index (modulo 8) is set in <paramref name="mask"/>.</summary>
    private static string ChangeCase(string name, byte mask) => string.Create(name.Length, (name, mask), static (span, state) =>
    {
        for (var i = 0; i < span.Length; i++)
        {
            var c = state.name[i];
            span[i] = (state.mask & (1 << (i % 8))) != 0 && char.IsAsciiLetter(c) ? (char)(c ^ 0x20) : c;
        }
    });

    private static bool EqualsIgnoreAsciiCase(string a, string b)
    {
        if (a.Length != b.Length)
            return false;

        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i] && !(char.IsAsciiLetter(a[i]) && (a[i] ^ 0x20) == b[i]))
                return false;
        }

        return true;
    }

    private static void CheckHtml(string input, string html, string language)
    {
        var text = new StringBuilder(input.Length);
        var depth = 0;
        var index = 0;
        while (index < html.Length)
        {
            var c = html[index];
            switch (c)
            {
                case '<':
                    var length = MatchEmitterTag(html, index, out var isOpening);
                    if (length == 0)
                        FuzzAssert.Fail($"A '<' at {index} of the output for '{language}' does not start an emitter tag: {FuzzAssert.Format(Excerpt(html, index))}");

                    depth += isOpening ? 1 : -1;
                    if (depth < 0)
                        FuzzAssert.Fail($"The </span> at {index} of the output for '{language}' closes no <span>");

                    index += length;
                    continue;

                case '&':
                    var entity = DecodeEntity(html, index, out var entityLength);
                    if (entity == '\0')
                        FuzzAssert.Fail($"The '&' at {index} of the output for '{language}' does not start one of the entities of the emitter: {FuzzAssert.Format(Excerpt(html, index))}");

                    text.Append(entity);
                    index += entityLength;
                    continue;

                case '>' or '"' or '\'':
                    FuzzAssert.Fail($"The '{c}' at {index} of the output for '{language}' is not escaped: {FuzzAssert.Format(Excerpt(html, index))}");
                    break;
            }

            // Markup between the two halves of a surrogate pair makes the output invalid UTF-16
            if (char.IsLowSurrogate(c) && text.Length > 0 && char.IsHighSurrogate(text[^1]) && !char.IsHighSurrogate(html[index - 1]))
                FuzzAssert.Fail($"A tag splits the surrogate pair before {index} in the output for '{language}': {FuzzAssert.Format(Excerpt(html, index))}");

            text.Append(c);
            index++;
        }

        FuzzAssert.Equal(0, depth, $"Some <span> are never closed in the output for '{language}'");
        FuzzAssert.Equal(input, text.ToString(), $"The text of the output for '{language}' is not the input");
    }

    /// <summary>Matches <c>&lt;/span&gt;</c> or <c>&lt;span class="[A-Za-z0-9_\- ]*"&gt;</c> at an index, and returns its length, or 0.</summary>
    private static int MatchEmitterTag(string html, int index, out bool isOpening)
    {
        isOpening = false;
        var rest = html.AsSpan(index);
        if (rest.StartsWith("</span>", StringComparison.Ordinal))
            return "</span>".Length;

        const string Start = "<span class=\"";
        if (!rest.StartsWith(Start, StringComparison.Ordinal))
            return 0;

        var position = Start.Length;
        while (position < rest.Length && (char.IsAsciiLetterOrDigit(rest[position]) || rest[position] is '_' or '-' or ' '))
        {
            position++;
        }

        if (!rest[position..].StartsWith("\">", StringComparison.Ordinal))
            return 0;

        isOpening = true;
        return position + 2;
    }

    /// <summary>Decodes one of the five entities the emitter writes, or returns <c>'\0'</c>.</summary>
    private static char DecodeEntity(string html, int index, out int length)
    {
        var rest = html.AsSpan(index);
        foreach (var (entity, value) in (ReadOnlySpan<(string, char)>)[("&amp;", '&'), ("&lt;", '<'), ("&gt;", '>'), ("&quot;", '"'), ("&#x27;", '\'')])
        {
            if (rest.StartsWith(entity, StringComparison.Ordinal))
            {
                length = entity.Length;
                return value;
            }
        }

        length = 0;
        return '\0';
    }

    private static string Excerpt(string html, int index)
    {
        var start = Math.Max(0, index - 40);
        return html[start..Math.Min(html.Length, index + 40)];
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Languages.Length; i++)
        {
            yield return CreateSeed(Languages[i], i, flags: 0, Snippets[i % Snippets.Length]);
        }

        foreach (var language in MainLanguages)
        {
            var index = Array.IndexOf(Languages, language);
            if (index < 0)
                continue;

            for (var snippet = 0; snippet < Snippets.Length; snippet++)
            {
                // Odd flags: illegal lexemes make the result plain text
                yield return CreateSeed(language + "-" + snippet, index, (byte)(snippet % 6), Snippets[snippet]);
            }

            // High bit: compare with a finite match timeout
            yield return CreateSeed(language + "-timeout", index, (byte)(0x80 | (index % 6)), Snippets[index % Snippets.Length]);
        }

        var coffeeScript = Array.IndexOf(Languages, "coffeescript");
        for (var i = 0; i < CoffeeScriptTexts.Length; i++)
        {
            yield return CreateSeed("coffeescript-functions-" + i, coffeeScript, flags: 0, CoffeeScriptTexts[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLanguageNameSeeds()
    {
        for (var i = 0; i < Languages.Length; i++)
        {
            yield return FuzzSeed.FromText("known-" + i, [(byte)((i & 1) << 1), (byte)i, (byte)(i >> 8), (byte)(i * 37)], Snippets[i % Snippets.Length]);
        }

        // Near misses: no other character folds to an ASCII letter, and the name is not trimmed
        string[] names = ["", "CSharp", "C#", "unknown", " c", "c ", "c\t", "\u017Fh", "\u212Ash", "\u0130ni", "\u0131ni", "\uFF43", "c\uD800", "\U0001F600", "language-c", "hljs", "js;", "c++\u0301"];
        for (var i = 0; i < names.Length; i++)
        {
            yield return FuzzSeed.FromText("name-" + i, [(byte)(1 | ((i & 1) << 1)), .. FuzzText.Encode(names[i]), 0], Snippets[i % Snippets.Length]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetClassPrefixSeeds()
    {
        string[] prefixes = ["hljs-", "", "x_-9", "my-", "A", "-", "_", "hljs-hljs-", "a b", "a\"b", "<", "&", "x>", "\u00E9", "\uD800", "\U0001F600", "a.b", "a\tb", "\uFF41"];
        for (var i = 0; i < prefixes.Length; i++)
        {
            var languageIndex = Array.IndexOf(Languages, MainLanguages[i % MainLanguages.Length]);
            yield return FuzzSeed.FromText("prefix-" + i, [(byte)languageIndex, (byte)(languageIndex >> 8), (byte)(i % 2), .. FuzzText.Encode(prefixes[i]), 0], Snippets[i % Snippets.Length]);
        }
    }

    /// <summary>
    /// The input is a byte of options (the low bit ignores the case, the other bits select what follows the words), the
    /// words separated by commas up to a 0 byte, then the text. <c>CommonModes.PrefixTree</c> rejects a word that is not
    /// ASCII with an <see cref="ArgumentException"/> when the case is ignored, and otherwise matches like the alternation
    /// of the words from the longest to the shortest: at a position, the words that match are prefixes of one another, and
    /// both patterns try the longest first. The matches are compared from every position of the start of the text.
    /// </summary>
    [FuzzTarget("highlight-prefix-tree", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetPrefixTreeSeeds))]
    [FuzzDictionary(nameof(PrefixTreeTokens))]
    internal static void HighlightPrefixTree(byte flags, ReadOnlySpan<byte> data)
    {
        var caseInsensitive = (flags & 1) != 0;
        var suffix = PrefixTreeSuffixes[(flags >> 1) % PrefixTreeSuffixes.Length];
        var words = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0)).Split(',');
        var text = FuzzText.Decode(data);
        var isValid = !caseInsensitive || words.All(word => Ascii.IsValid(word));

        string tree;
        try
        {
            tree = CommonModes.PrefixTree(words, caseInsensitive);
        }
        catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException))
        {
            FuzzAssert.False(isValid, $"The words are rejected: {ex.Message}");
            return;
        }

        FuzzAssert.True(isValid, "A word that is not ASCII is accepted when the case is ignored");

        var alternation = string.Join('|', words
            .Select(word => caseInsensitive ? word.ToLowerInvariant() : word)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(word => word.Length)
            .Select(Regex.Escape));
        var options = RegexOptions.Multiline | RegexOptions.CultureInvariant | (caseInsensitive ? RegexOptions.IgnoreCase : RegexOptions.None);
        var expected = new Regex("(" + alternation + ")" + suffix, options, Timeout.InfiniteTimeSpan);
        var actual = new Regex("(" + tree + ")" + suffix, options, Timeout.InfiniteTimeSpan);

        // A match can scan the whole text, so only the first positions are tried, to keep an input linear
        var end = Math.Min(text.Length, 256);
        for (var start = 0; start <= end; start++)
        {
            FuzzAssert.Equal(DescribeMatch(expected.Match(text, start)), DescribeMatch(actual.Match(text, start)), $"The prefix tree '{tree}' does not match like the alternation '{alternation}' from the position {start}");
        }
    }

    private static string DescribeMatch(Match match) => match.Success ? match.Index + ":" + match.Groups[1].Value + ":" + match.Value : "none";

    private static IEnumerable<(string Name, byte[] Data)> GetPrefixTreeSeeds()
    {
        // The lists of the CSS grammar, with what follows them there, on a style sheet (case-insensitive)
        (string Name, IEnumerable<string> Words, int Suffix)[] lists =
        [
            ("css-units", Css.Units, 0),
            ("css-pseudo-classes", Css.PseudoClasses, 0),
            ("css-pseudo-elements", Css.PseudoElements, 0),
            ("css-attributes", Css.Attributes, 1),
            ("css-tags", Css.HtmlTags.Concat(Css.SvgTags), 1),
        ];
        const string StyleSheet = "BODY, div > p:first-child::before, a:Hover { border-top-color: #fff; margin: 1.5EM 2px 10% 0; Font-Size: 3rem; }\nsvg feGaussianBlur { transition: all 2s; } li:nth-last-of-type(2n) {}\n";
        foreach (var (name, words, suffix) in lists)
        {
            yield return FuzzSeed.FromText(name, [(byte)(1 | (suffix << 1)), .. FuzzText.Encode(string.Join(',', words)), 0], StyleSheet);
        }

        // Words that are prefixes of one another, with every suffix, matched with and without the case
        const string Words = "border,border-top,border-top-color,box,b,,a-,ab";
        const string Text = "border-top-colors BORDER-TOP Box b-a- ab(a b\nborder-to Border-Top-Color(Ka é";
        for (var suffix = 0; suffix < PrefixTreeSuffixes.Length; suffix++)
        {
            yield return FuzzSeed.FromText("words-" + suffix, [(byte)(suffix << 1), .. FuzzText.Encode(Words), 0], Text);
            yield return FuzzSeed.FromText("words-ignore-case-" + suffix, [(byte)(1 | (suffix << 1)), .. FuzzText.Encode(Words), 0], Text);
        }

        // A word that is not ASCII: accepted with the case, rejected without
        yield return FuzzSeed.FromText("non-ascii", [0, .. FuzzText.Encode("café,cafe,\U0001F600"), 0], "café cafe \U0001F600");
        yield return FuzzSeed.FromText("non-ascii-ignore-case", [1, .. FuzzText.Encode("café,cafe"), 0], "CAFÉ");
    }

    private static (string Name, byte[] Data) CreateSeed(string name, int languageIndex, byte flags, string text) =>FuzzSeed.FromText(name, [(byte)languageIndex, (byte)(languageIndex >> 8), flags], text);
}
