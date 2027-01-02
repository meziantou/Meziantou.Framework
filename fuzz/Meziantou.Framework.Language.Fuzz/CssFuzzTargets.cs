using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Language.Css;

namespace Meziantou.Framework.Language.Fuzz;

/// <summary>
/// CSS style sheets and declaration lists: the shared invariants, the statements of the root reproducing the text, the
/// value helpers of <see cref="CssExtensions"/> on every token the parser produced, the diagnostics being on the text they
/// are about, a byte order mark changing nothing, and a rewritten tree keeping the kinds of its nodes.
/// </summary>
public static class CssFuzzTargets
{
    /// <summary>Separates the style sheet from the text that an edit inserts. UTF-8 never has this byte.</summary>
    private const byte InsertedTextSeparator = 0xFF;

    private static readonly string[] Tokens =
    [
        "@media ", "@supports ", "@import ", "@font-face", "@keyframes ", "@layer ", "@container ", "@page", "@namespace ", "@charset \"utf-8\";", "@scope", "@property --x",
        "unicode-range", "U+0025-00FF", "u+4??", "!important", "url(", "url(\"", "/*", "*/", "<!--", "-->", ":hover", "::before", ":nth-child(", ":nth-last-of-type(", ":heading(", "1.5", ":local-link(", "::picker(select)", "::picker(", "2n+1", "-n+3", "2147483648", "odd", "even", " of ",
        ":is(", ":where(", ":not(", ":has(", ":lang(", ":host(", "::part(", "[", "]", "=", "~=", "|=", "^=", "$=", "*=", " i]", " s]", "||", "|", ">", "+", "~", "&", "*",
        "{", "}", "(", ")", ";", ":", ",", "\\", "\\31 ", "\"", "'", "#", "#id", ".", ".cls", "-", "--", "--x", "1e3", "-.5", "10px", "50%", "1\\70x",
        "@color-profile ", "@custom-selector ", ":--x", "::marker", "::first-letter", "::slotted(", "style(", "selector(", "not(", "entry ", "scroll ", "initial", "default", "layer(", "\uFEFF", "\u00A0", "\u2014",
        "calc(", "var(--x)", "and", "or", "not", "only", "screen", "(min-width: 10px)", "(width >= 600px)", "<", "<=", ">=", "from", "to", "@", "\n", "\t", "\f", "\r\n", " ",
    ];

    /// <summary>Byte 0: bit 0 parses a declaration list instead of a style sheet. Byte 1: the nesting limit. Then the CSS.</summary>
    [FuzzTarget("language-css")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(byte flags, byte depth, string text)
    {
        var options = new CssParseOptions
        {
            SourceKind = (flags & 1) == 0 ? CssSourceKind.StyleSheet : CssSourceKind.DeclarationList,
            MaxDepth = LanguageFuzzInput.ReadDepth(depth),
        };

        var tree = CssSyntaxTree.ParseText(text, options);
        var shape = SyntaxTreeInvariants.Check(tree, text, "CSS", diagnosticsOnNodes: true, diagnosticsInSourceOrder: true);
        var root = tree.GetRoot();
        FuzzAssert.Equal(text, root.Statements.ToFullString() + root.EndOfFileToken.ToFullString(), "The statements and the end of the file do not reproduce the text");

        foreach (var token in shape.Tokens)
        {
            CheckToken(token);
        }

        CheckHeadings(root);
        CheckAnPlusB(root);
        var diagnostics = tree.GetDiagnostics().ToArray();
        CheckDiagnostics(diagnostics, text);
        CheckByteOrderMark(diagnostics, text, options);

        var walker = new CountingWalker();
        try
        {
            walker.Visit(root);
            CheckKinds(root);
        }
        catch (InsufficientExecutionStackException)
        {
            // Documented by the walker for a tree nested too deeply to walk
            return;
        }

        SyntaxTreeInvariants.CheckWalker(shape, walker.TokenCount, walker.TriviaCount);
    }

    /// <summary>
    /// Byte 0: the options, as for <see cref="Parse"/>. Byte 1: the nesting limit. Bytes 2-3: where the edit starts. Byte 4: how
    /// many characters it removes. Then the CSS, then 0xFF and the text the edit inserts. The edit is then undone, which must
    /// give the tree of the original text back.
    /// </summary>
    [FuzzTarget("language-css-incremental")]
    [FuzzSeedSource(nameof(GetIncrementalSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Incremental(ReadOnlySpan<byte> data)
    {
        var options = new CssParseOptions
        {
            SourceKind = (FuzzReader.ReadByte(ref data) & 1) == 0 ? CssSourceKind.StyleSheet : CssSourceKind.DeclarationList,
            MaxDepth = LanguageFuzzInput.ReadDepth(FuzzReader.ReadByte(ref data)),
        };

        var start = FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8);
        var removed = (int)FuzzReader.ReadByte(ref data);
        var originalText = FuzzText.Decode(FuzzReader.ReadUntil(ref data, InsertedTextSeparator));
        var inserted = FuzzText.Decode(data);

        start %= originalText.Length + 1;
        removed %= originalText.Length - start + 1;
        var removedText = originalText.Substring(start, removed);
        var newText = string.Concat(originalText.AsSpan(0, start), inserted, originalText.AsSpan(start + removed));
        var edit = $"replacing [{start}..{start + removed}) with {FuzzAssert.Format(inserted)} in {FuzzAssert.Format(originalText)}";

        var original = CssSyntaxTree.ParseText(originalText, options);
        var edited = original.WithChanges(new TextChange(new TextSpan(start, removed), inserted));
        AssertSameAsFullParse(edited, newText, edit);

        var undone = edited.WithChanges(new TextChange(new TextSpan(start, inserted.Length), removedText));
        AssertSameAsFullParse(undone, originalText, "undoing " + edit);

        static void AssertSameAsFullParse(CssSyntaxTree incremental, string expectedText, string context)
        {
            SyntaxTreeInvariants.Check(incremental, expectedText, "CSS", diagnosticsOnNodes: true, diagnosticsInSourceOrder: true);
            SyntaxTreeInvariants.CheckSameTree(incremental, CssSyntaxTree.ParseText(expectedText, incremental.Options), context);
        }
    }

    /// <summary>The diagnostics about a single token point at that token, rather than at one that looks like it.</summary>
    private static void CheckDiagnostics(Diagnostic[] diagnostics, string text)
    {
        foreach (var diagnostic in diagnostics)
        {
            var span = diagnostic.Location.SourceSpan;
            var covered = text.AsSpan(span.Start, span.Length);
            switch (diagnostic.Id)
            {
                case "CSS0005":
                    FuzzAssert.True(covered is [>= '\u0080'], $"The unusual character of an identifier is {FuzzAssert.Format(covered.ToString())}");
                    break;

                case "CSS0018":
                    FuzzAssert.Equal("!", covered.ToString(), "An invalid !important is not reported at its '!'");
                    break;
            }
        }
    }

    /// <summary>The levels of a <c>:heading()</c> without diagnostics are integers.</summary>
    private static void CheckHeadings(CssStyleSheetSyntax root)
    {
        foreach (var selector in root.DescendantNodes().OfType<CssFunctionalPseudoSelectorSyntax>())
        {
            if (selector.IsPseudoElement || !selector.Name.Equals("heading", StringComparison.OrdinalIgnoreCase) || selector.ContainsDiagnostics || selector.Argument is null)
                continue;

            foreach (var token in selector.Argument.DescendantTokens())
            {
                FuzzAssert.True(token.Kind() is SyntaxKind.CommaToken || token.IsInteger(), $"{FuzzAssert.Format(selector.ToString())} has the level {FuzzAssert.Format(token.Text)}");
            }
        }
    }

    /// <summary>The whitespace around the offset of An+B does not change A and B, although it changes the tokens.</summary>
    private static void CheckAnPlusB(CssStyleSheetSyntax root)
    {
        foreach (var anPlusB in root.DescendantNodes().OfType<CssAnPlusBSyntax>())
        {
            if (!anPlusB.IsValid)
                continue;

            var compact = string.Concat(anPlusB.Tokens.Select(token => token.Text));
            var sign = compact.LastIndexOfAny(['+', '-']);
            if (sign <= 0 || compact[sign - 1] is not ('n' or 'N') || sign == compact.Length - 1 || compact.AsSpan(sign + 1).ContainsAnyExceptInRange('0', '9'))
                continue;

            var spaced = $"{compact.AsSpan(0, sign)} {compact[sign]} {compact.AsSpan(sign + 1)}";
            var other = CssSyntaxTree.ParseText(":nth-child(" + spaced + "){}").GetRoot().DescendantNodes().OfType<CssAnPlusBSyntax>().Single();
            FuzzAssert.Equal((anPlusB.A, anPlusB.B), (other.A, other.B), $"{FuzzAssert.Format(anPlusB.ToString())} and {FuzzAssert.Format(spaced)} are not the same An+B");
        }
    }

    /// <summary>A byte order mark is trivia: the text after it has the same diagnostics, one character further.</summary>
    private static void CheckByteOrderMark(Diagnostic[] diagnostics, string text, CssParseOptions options)
    {
        if (text is ['\uFEFF', ..])
            return;

        var expected = diagnostics.Select(diagnostic => (diagnostic.Id, Start: diagnostic.Location.SourceSpan.Start + 1, diagnostic.Location.SourceSpan.Length, diagnostic.Message));
        var actual = CssSyntaxTree.ParseText("\uFEFF" + text, options).GetDiagnostics().Select(diagnostic => (diagnostic.Id, diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length, diagnostic.Message));
        FuzzAssert.True(expected.SequenceEqual(actual), "A byte order mark changes the diagnostics");
    }

    /// <summary>The kind the parser gives to a node is the one its tokens determine, which is what an edited node gets.</summary>
    private static void CheckKinds(CssStyleSheetSyntax root)
    {
        var rewritten = new TriviaRewriter().Visit(root);
        FuzzAssert.True(rewritten is not null, "A rewriter that only changes trivia removes the root");
        FuzzAssert.True(root.DescendantNodes().Select(node => node.RawKind).SequenceEqual(rewritten.DescendantNodes().Select(node => node.RawKind)), "A rewriter that only changes trivia changes the kind of a node");
    }

    private static void CheckToken(SyntaxToken token)
    {
        var kind = token.Kind();
        var number = token.GetNumericValue();
        var isNumeric = SyntaxFacts.IsNumeric(kind);
        if (isNumeric && !token.IsMissing)
        {
            FuzzAssert.True(number is not null, $"The numeric token {FuzzAssert.Format(token.Text)} has no value");
            FuzzAssert.False(double.IsNaN(number.Value), $"The numeric token {FuzzAssert.Format(token.Text)} is NaN");
        }
        else if (!isNumeric)
        {
            FuzzAssert.True(number is null, $"The {kind} {FuzzAssert.Format(token.Text)} has a numeric value");
        }

        if (token.IsInteger())
        {
            FuzzAssert.True(isNumeric, $"The {kind} {FuzzAssert.Format(token.Text)} is an integer");
            if (number is { } value)
            {
                FuzzAssert.True(double.IsInteger(value) || double.IsInfinity(value), $"The integer token {FuzzAssert.Format(token.Text)} has the value {value}");
            }
        }

        var unit = token.GetUnit();
        if (kind is SyntaxKind.DimensionToken && !token.IsMissing)
        {
            FuzzAssert.False(string.IsNullOrEmpty(unit), $"The dimension token {FuzzAssert.Format(token.Text)} has no unit");
        }
        else if (kind is not SyntaxKind.DimensionToken)
        {
            FuzzAssert.True(unit is null, $"The {kind} {FuzzAssert.Format(token.Text)} has a unit");
        }

        _ = token.IsIdHash();
        if (token.GetUnicodeRange() is { } range)
        {
            FuzzAssert.True(kind is SyntaxKind.UnicodeRangeToken, $"The {kind} {FuzzAssert.Format(token.Text)} has a unicode range");
            FuzzAssert.True(range.Start >= 0 && range.End >= 0, $"The unicode-range token {FuzzAssert.Format(token.Text)} has the range {range.Start}-{range.End}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        string[] files = ["component_value_list.json", "one_component_value.json", "one_declaration.json", "blocks_contents.json", "one_rule.json", "stylesheet.json", "An+B.json"];
        foreach (var file in files)
        {
            byte flags = file is "one_declaration.json" or "blocks_contents.json" ? (byte)1 : (byte)0;
            using var document = FuzzResources.ReadJson(typeof(CssFuzzTargets).Assembly, "css-parsing-tests." + file);
            var cases = document.RootElement;
            for (var i = 0; i + 1 < cases.GetArrayLength(); i += 2)
            {
                var input = cases[i].GetString()!;

                // The An+B cases are the argument of a pseudo-class, which is where the parser reads them
                var text = file is "An+B.json" ? "li:nth-child(" + input + ") {}" : input;
                yield return FuzzSeed.FromText(FormattableString.Invariant($"{file}-{i / 2}"), [flags, 0], text);
            }
        }

        yield return FuzzSeed.FromText("media", [0, 0], "@media screen and (min-width: 600px), print and (orientation: landscape) { .a > .b + .c ~ .d { color: red !important } }");
        yield return FuzzSeed.FromText("supports", [0, 0], "@supports (display: grid) and (not (display: inline-grid)) { div { display: grid } }\n@supports selector(:has(a)) {}");
        yield return FuzzSeed.FromText("font-face", [0, 0], "@font-face { font-family: \"X\"; src: url(x.woff2) format(\"woff2\"); unicode-range: U+0025-00FF, u+4??; }");
        yield return FuzzSeed.FromText("keyframes", [0, 0], "@keyframes spin { from { transform: rotate(0deg) } 50% { opacity: .5 } to { transform: rotate(1turn) } }");
        yield return FuzzSeed.FromText("layers", [0, 0], "@import url(\"a.css\") layer(base) supports(display: grid) screen;\n@layer base, components;\n@layer base { html { color: black } }");
        yield return FuzzSeed.FromText("container", [0, 0], "@container sidebar (width >= 400px) and style(--responsive: true) { .card { display: flex } }");
        yield return FuzzSeed.FromText("nesting", [0, 0], ".card { color: red; &:hover { color: blue } .child & { margin: 0 } > p { padding: 1px 2px } @media (width < 10em) { color: green } }");
        yield return FuzzSeed.FromText("selectors", [0, 0], "a[href^='http' i], input:not([type=\"text\" s]), li:nth-child(2n+1 of .x), :is(h1, h2)::before, svg|rect, *|*, #id.cls:where(:focus-visible), ns|e[ns|attr] {}");
        yield return FuzzSeed.FromText("escapes", [0, 0], ".\\31 23 { content: \"\\201C\\\"\"; width: calc(100% - 2 * var(--gap, 1em)); } /* comment */ <!-- --> #\\@x {}");
        yield return FuzzSeed.FromText("page", [0, 0], "@charset \"utf-8\";\n@namespace svg url(http://www.w3.org/2000/svg);\n@page :first { margin: 1in; @top-left { content: \"x\" } }");
        yield return FuzzSeed.FromText("declarations", [1, 0], "color: red; background: url(a.png) no-repeat; --custom: { a b }; margin: -1.5e2px 50% 0 auto !important");
        yield return FuzzSeed.FromText("byte-order-mark", [0, 0], "\uFEFF@charset \"utf-8\";\n.card{}");
        yield return FuzzSeed.FromText("layer-keywords", [0, 0], "@layer a.initial, default; @import url(a.css) layer(b.unset); @layer x; @import 'b.css';");
        yield return FuzzSeed.FromText("placement", [0, 0], "a!b{} @keyframes none{} @import 'x'; @namespace 12; @namespace ns url(x); ns|a{} @import 'y';");
        yield return FuzzSeed.FromText("unmatched-closers", [0, 0], "a{ color: calc(1px + 2px)); b: ( ] ) ] ! x; --x: { ) } a ! b; y:f(!) !; }");
        yield return FuzzSeed.FromText("style-ranges", [0, 0], "@container style(--x > 10px) and style((1px < --y <= calc(2px) a)) or style(--z = ) { a {} }");
        yield return FuzzSeed.FromText("pseudo-elements", [0, 0], "a:not(::before), a::before b, ::before::marker, :has(:not(:has(b))), :is(::after, c), ::slotted(d::before) {} a:is(::before):hover{} @scope (a::before) {}");
        yield return FuzzSeed.FromText("pseudo-arguments", [0, 0], ":heading(0, -1), :heading(1.5), :heading(1e0,), :local-link(1), :local-link(-1), ::picker(SELECT), ::picker(foo) {}");
        yield return FuzzSeed.FromText("an-plus-b-limits", [0, 0], ":nth-child(n-2147483648), :nth-child(2n- 2147483648), :nth-child(-n - 2147483648), :nth-child(+n -2147483649), :nth-child(n+2147483648) {}");
        yield return FuzzSeed.FromText("nested-failures", [0, 0], "@media ((((a b c) x) x) x) {} @supports (f([a (b] c) x) x) {} :is(:is(:is(a !) !) !) {}");
        yield return FuzzSeed.FromText("nested-rules-like-declarations", [0, 0], "a { b:hover {} b:hover {} b:hover {} c:d {} e } f:g {} h:i {}");
        yield return FuzzSeed.FromText("timeline-ranges", [0, 0], "@keyframes k { entry 150% {} entry -10%, scroll 10% {} 150% {} }");
        yield return FuzzSeed.FromText("missing-spaces", [0, 0], "@supports not(display: grid) {} @media not(color) {} @container and(width > 1px) {}");
        yield return FuzzSeed.FromText("unusual-characters", [0, 0], "a{color:\u00A0red} a\u2014b, .\u201Cc\u201D, .\\\u00A0 { d: 1p\u2212x f\u00D7() }");
        yield return FuzzSeed.FromText("custom-selector", [0, 0], "@custom-selector :--heading h1, h2; @color-profile --a { src: url(a.icc) } :--heading ::first-letter::prefix {}");
        yield return FuzzSeed.FromText("deep", [0, 1], "a { b { c { d { color: red } } } } @media (a) { @media (b) { x { y: z } } }");
    }

    /// <summary>Edits the style sheets of <see cref="GetSeeds"/> between the statements and in them, then ones whose statements depend on each other.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetIncrementalSeeds()
    {
        string[] insertions = ["", "x", "{", "}", ";", "/*", "*/", "\"", "(", "\n", "@import 'z';", "a{}", "<!--", "@namespace svg url(z);"];
        string[] styleSheets =
        [
            "@namespace svg url(x);@namespace a url(y);svg|a{} b{} a|c{} d{}",
            "@layer a;@import 'x';@layer b;@import 'y';c{} @import 'z';",
            "@charset \"utf-8\";a{}\r\nb{} /* x */\r\n/* y */ c{} } d{} {} {}",
            "<!-- a{} --> b{unicode-range:U+26} c;d{} @x; @x{} e{(} f{}) g{} h{",
        ];

        var index = 0;
        foreach (var (name, data) in GetSeeds().Concat(styleSheets.SelectMany((text, i) => insertions.Select((_, j) => FuzzSeed.FromText(FormattableString.Invariant($"dependent-{i}-{j}"), [0, 0], text)))))
        {
            var length = data.Length - 2;
            var start = length * (index % 5) / 5;
            yield return ("edit-" + name, [data[0], data[1], (byte)start, (byte)(start >> 8), (byte)(index % 3), .. data.AsSpan(2), InsertedTextSeparator, .. FuzzText.Encode(insertions[index % insertions.Length])]);
            index++;
        }
    }

    private sealed class TriviaRewriter : CssSyntaxRewriter
    {
        public override SyntaxToken VisitToken(SyntaxToken token) => token.WithTrailingTrivia(SyntaxFactory.Space);
    }

    private sealed class CountingWalker() : CssSyntaxWalker(SyntaxWalkerDepth.Trivia)
    {
        public int TokenCount { get; private set; }

        public int TriviaCount { get; private set; }

        public override void VisitToken(SyntaxToken token)
        {
            TokenCount++;
            base.VisitToken(token);
        }

        public override void VisitTrivia(SyntaxTrivia trivia) => TriviaCount++;
    }
}
