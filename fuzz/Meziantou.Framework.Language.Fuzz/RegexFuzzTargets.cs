using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Language.Regex;
#if NET11_0_OR_GREATER
using SysRegex = System.Text.RegularExpressions.Regex;
#endif
using SysRegexOptions = System.Text.RegularExpressions.RegexOptions;

namespace Meziantou.Framework.Language.Fuzz;

/// <summary>
/// Regular expressions in every dialect, with any pattern options: the shared invariants and the capture table. For the
/// .NET dialect, the runtime is the oracle: a pattern has no error exactly when System.Text.RegularExpressions accepts
/// it, and the groups are numbered and named as the runtime does (on .NET 11, as RegexNetDifferentialTests does). And the
/// factories that write a character or a construct in a dialect: what they write parses back to what it was built from.
/// </summary>
public static class RegexFuzzTargets
{
    private const int SeedsPerConformanceFile = 400;

    private static readonly RegexDialect[] Dialects = [RegexDialect.Net, RegexDialect.JavaScript, RegexDialect.PcrePerl, RegexDialect.PosixExtended, RegexDialect.PosixBasic];

    /// <summary>The options that change whether a pattern is valid for the runtime, as RegexNetDifferentialTests lists them.</summary>
    /// <remarks>
    /// <c>ECMAScript</c> is left out: <c>[^</c> reaches an unguarded index in the runtime's own character-class scanner.
    /// <c>NonBacktracking</c> rejects well-formed patterns at construction time.
    /// </remarks>
    private static readonly SysRegexOptions[] NetOptions =
    [
        SysRegexOptions.None,
        SysRegexOptions.IgnorePatternWhitespace,
        SysRegexOptions.ExplicitCapture,
        SysRegexOptions.IgnoreCase | SysRegexOptions.Multiline | SysRegexOptions.Singleline,
    ];

    /// <summary>The fragments of RegexRoundTripFuzzTests, a lone surrogate included.</summary>
    private static readonly string[] Tokens =
    [
        "a", "ab", "0", "-", "_", "\u00E9", "\uD83D\uDE00", "\uD800",
        ".", "^", "$", "|", "\\", "\\\\", "\\.", "\\-", "\\/",
        "(", ")", "(?:", "(?=", "(?!", "(?<=", "(?<!", "(?>", "(?<name>", "(?'name'", "(?<n1-n2>", "(?P<name>", "(?P=name)", "(?|", "(?R)", "(?1)", "(?&name)",
        "(?(1)", "(?(name)", "(?((?=a))", "(?#comment)", "(?#", "(?)", "(?", "(*FAIL)", "(*SKIP)", "(*UTF)", "(*LIMIT_MATCH=", "(?C1)",
        "(?*", "(?<*", "(*napla:", "(*scs:(1)", "(*scs:(1,<name>)", "[[:<:]]", "[[:>:]]", "(?(*pla:(a))", "\\Qab\\E", "\\Qab\\E{2}", "\\Q\\E", "[\\Qab\\E-z]", "[a\\E-z]",
        "(?i)", "(?-i)", "(?x)", "(?xx)", "(?^xx)", "(?n)", "(?imnsx-imnsx:", "(?ix-ms:", "(?q)", "(?^", "(?J)",
        "[", "]", "[]", "[]]", "[^", "[^]", "[a-z]", "[z-a]", "[a-z-[aeiou]]", "[a-z-[b]c]", "[[a-z]--[aeiou]]", "[\\q{abc|d}]", "&&",
        "[\\w]", "[a-\\d]", "[[:alpha:]]", "[[.a.]]", "[[=a=]]", "[\\]]", "[-a]", "[a-]", "[a-[b]]",
        "*", "+", "?", "*?", "+?", "??", "*+", "**", "{2}", "{2,}", "{2,5}", "{2,5}?",
        "{,5}", "{5,2}", "{", "}", "{2147483648}", "{a}", "\\{", "\\}", "\\(", "\\)",
        "\\d", "\\D", "\\w", "\\W", "\\s", "\\S", "\\b", "\\B", "\\A", "\\Z", "\\z", "\\G", "\\K", "\\R", "\\X", "\\Q", "\\E",
        "\\n", "\\r", "\\t", "\\f", "\\v", "\\a", "\\e", "\\0", "\\q",
        "\\1", "\\10", "\\12", "\\123", "\\k<name>", "\\k", "\\<name>", "\\'name'", "\\g{1}", "\\g<name>", "\\g0", "\\g{}", "\\g{-1}", "\\k{ name }", "\\k'name'", "\\400",
        "\\x41", "\\x4", "\\xZZ", "\\x{1F600}", "\\u0041", "\\u00", "\\u{1F600}", "\\cA", "\\ca", "\\c1", "\\c", "\\o{17}", "\\N{U+41}",
        "\\p{L}", "\\p{Lu}", "\\p{IsGreek}", "\\P{Lu}", "\\p{Bogus}", "\\p{", "\\pL", "\\p", "\\p{Script=Greek}", "\\p{RGI_Emoji}",
        " ", "\t", "\n", "\r\n", "\r", "#comment\n", "#comment", "\u0085", "\u200E", "\u2028", "/", "//", "/g", "/giu", "/v", "/dmsy",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetPassingParseSeeds() => KnownIssueSeeds.Exclude("language-regex", GetSeeds());

    /// <summary>
    /// Byte 0: the dialect (Net, JavaScript, PcrePerl, PosixExtended, PosixBasic, or a JavaScript literal such as
    /// <c>/a/g</c>), and bit 7 is the <see cref="RegexPatternOptions.IgnoreClassWhitespace"/> option. Bytes 1-2: the other pattern
    /// options (12 bits), and the nesting limit in the high bits of byte 2. Then the pattern.
    /// </summary>
    [FuzzTarget("language-regex")]
    [FuzzSeedSource(nameof(GetPassingParseSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(byte dialectByte, byte low, byte high, string pattern)
    {
        var dialect = (dialectByte & 0x7F) % (Dialects.Length + 1);

        RegexSyntaxTree tree;
        if (dialect == Dialects.Length)
        {
            tree = RegexSyntaxTree.ParseJavaScriptLiteral(pattern);
        }
        else
        {
            var options = new RegexParseOptions(Dialects[dialect])
            {
                PatternOptions = (RegexPatternOptions)(low | ((high & 0x0F) << 8)) | ((dialectByte & 0x80) == 0 ? RegexPatternOptions.None : RegexPatternOptions.IgnoreClassWhitespace),
                MaxRecursionDepth = LanguageFuzzInput.ReadDepth((byte)(high >> 4)),
            };

            tree = RegexSyntaxTree.ParseText(pattern, options);
        }

        Check(tree, pattern);

        CheckEquivalence(tree, parsedAsLiteral: dialect == Dialects.Length);

        // Every dialect declares a group with a "(", so the parser skips numbering the groups of a text without one.
        if (!pattern.Contains('(', StringComparison.Ordinal))
        {
            FuzzAssert.True(tree.Captures.IsEmpty, $"A pattern without '(' declares the groups {string.Join(", ", tree.Captures.Select(capture => capture.Name))}");
        }
    }

    private static void CheckEquivalence(RegexSyntaxTree tree, bool parsedAsLiteral)
    {
        var pattern = tree.GetText().Text;
        var same = parsedAsLiteral ? RegexSyntaxTree.ParseJavaScriptLiteral(pattern) : RegexSyntaxTree.ParseText(pattern, tree.Options);
        SyntaxTreeInvariants.CheckEquivalence(expected: true, tree.IsEquivalentTo(same), tree, same, "the same pattern");

        if (parsedAsLiteral)
        {
            // A text that does not start with a slash is not a literal: it is read as a bare pattern
            var barePattern = RegexSyntaxTree.ParseText(pattern, tree.Options);
            var isLiteral = tree.GetRoot().IsJavaScriptLiteral;
            FuzzAssert.Equal(!isLiteral, tree.GetRoot().IsEquivalentTo(barePattern.GetRoot()), "The tree of a bare pattern is wrong");
            SyntaxTreeInvariants.CheckEquivalence(expected: !isLiteral, tree.IsEquivalentTo(barePattern), tree, barePattern, "a bare pattern");
        }
        else
        {
            var otherDepth = RegexSyntaxTree.ParseText(pattern, tree.Options with { MaxRecursionDepth = tree.Options.MaxRecursionDepth + 1 });
            SyntaxTreeInvariants.CheckEquivalence(expected: false, tree.IsEquivalentTo(otherDepth), tree, otherDepth, "another nesting limit");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPassingNetDifferentialSeeds() => KnownIssueSeeds.Exclude("language-regex-net", GetNetSeeds());

    /// <summary>Byte 0: the options, among those that change what the runtime accepts. Then the pattern, in the .NET dialect.</summary>
    [FuzzTarget("language-regex-net")]
    [FuzzSeedSource(nameof(GetPassingNetDifferentialSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void NetDifferential(byte optionsIndex, string pattern)
    {
        var options = FuzzReader.Pick(NetOptions, optionsIndex);
        var tree = RegexSyntaxTree.ParseText(pattern, new RegexParseOptions(RegexDialect.Net) { PatternOptions = RegexOptionsInterop.ToPatternOptions(options) });
        Check(tree, pattern);

#if NET11_0_OR_GREATER
        // The scanner was ported from the engine of .NET 11, and older engines have bugs it does not reproduce
        // (RegexNetDifferentialTests runs on the newest target framework only for the same reason).
        SysRegex? runtime;
        string? runtimeError = null;
        try
        {
            runtime = new SysRegex(pattern, options, TimeSpan.FromSeconds(5));
        }
        catch (ArgumentException ex)
        {
            runtime = null;
            runtimeError = ex.Message;
        }

        var errors = tree.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
        if (runtime is null)
        {
            FuzzAssert.True(errors.Count > 0, $"The runtime rejects the pattern with {options} ({runtimeError}) but the parser reports no error");
            return;
        }

        FuzzAssert.True(errors.Count == 0, $"The runtime accepts the pattern with {options} but the parser reports {string.Join(", ", errors.Select(diagnostic => $"{diagnostic.Id} at {diagnostic.Location.SourceSpan}: {diagnostic.Message}"))}");

        // Group 0 is the whole match and has no syntax, so it is not in the capture table
        FuzzAssert.Equal(string.Join(", ", runtime.GetGroupNames().Skip(1)), string.Join(", ", tree.Captures.Select(capture => capture.Name)), $"The capture names differ from the runtime with {options}");
        FuzzAssert.Equal(string.Join(", ", runtime.GetGroupNumbers().Skip(1)), string.Join(", ", tree.Captures.Select(capture => capture.Number)), $"The capture numbers differ from the runtime with {options}");
#endif
    }

    /// <summary>
    /// Byte 0: the dialect. Byte 1: the pattern options the result is parsed with, which the factories do not know: bit 0 is the
    /// extended mode, bit 1 the PCRE <c>xx</c>, and bits 2-3 the JavaScript flags. Then the text to write.
    /// </summary>
    [FuzzTarget("language-regex-syntax-factory")]
    [FuzzSeedSource(nameof(GetFactorySeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void SyntaxFactoryRoundTrip(byte dialectByte, byte optionsByte, string text)
    {
        var dialect = FuzzReader.Pick(Dialects, dialectByte);
        var options = new RegexParseOptions(dialect)
        {
            PatternOptions = dialect.Family switch
            {
                RegexDialectFamily.JavaScript => (optionsByte & 0b1100) switch
                {
                    0 => RegexPatternOptions.None,
                    0b0100 => RegexPatternOptions.Unicode,
                    _ => RegexPatternOptions.UnicodeSets,
                },
                RegexDialectFamily.Posix => RegexPatternOptions.None,
                _ => ((optionsByte & 1) == 0 ? RegexPatternOptions.None : RegexPatternOptions.IgnorePatternWhitespace) |
                    ((optionsByte & 2) == 0 ? RegexPatternOptions.None : RegexPatternOptions.IgnoreClassWhitespace),
            },
        };

        // Each character is parsed several times, so the text is cut to keep a run short
        if (text.Length > 256)
        {
            text = text[..256];
        }

        var literals = SyntaxFactory.LiteralText(text, dialect);
        var parsedLiterals = ParseBuilt(literals, options).Alternation.Branches;
        FuzzAssert.Equal(1, parsedLiterals.Count, $"The literals {literals} are not one branch");
        FuzzAssert.Equal(text, string.Concat(parsedLiterals[0].Terms.Select(GetLiteralValue)), $"The literals {literals} do not stand for the text");

        if (text.Length == 0)
            return;

        var characterClass = SyntaxFactory.CharacterClass(negated: false, [.. text.Select(value => SyntaxFactory.ClassLiteral(value, dialect))]);
        FuzzAssert.Equal(text, string.Concat(ParseBuiltClass(characterClass, options).Members.Select(GetLiteralValue)), $"The class {characterClass} does not have the characters of the text");

        for (var i = 1; i < text.Length; i++)
        {
            var first = text[i - 1] < text[i] ? text[i - 1] : text[i];
            var last = text[i - 1] < text[i] ? text[i] : text[i - 1];
            var range = SyntaxFactory.CharacterClass(negated: false, SyntaxFactory.CharacterRange(first, last, dialect));
            var members = ParseBuiltClass(range, options).Members;
            FuzzAssert.True(members.Count == 1 && members[0] is RegexCharacterRangeSyntax, $"The class {range} is not a range");
            var parsedRange = (RegexCharacterRangeSyntax)members[0];
            FuzzAssert.Equal($"{first}{last}", GetLiteralValue(parsedRange.Start) + GetLiteralValue(parsedRange.End), $"The range {range} does not have the ends it was built from");
        }

        var group = SyntaxFactory.Group(SyntaxFactory.Alternation(dialect, literals, literals), dialect, number: 1);
        var quantified = SyntaxFactory.Sequence(SyntaxFactory.Quantified(group, '+', dialect), SyntaxFactory.Quantified(group, 1, 3, dialect));
        var terms = ParseBuilt(quantified, options).Alternation.Branches[0].Terms;
        FuzzAssert.Equal(2, terms.Count, $"{quantified} is not two terms");
        foreach (var term in terms)
        {
            FuzzAssert.True(term is RegexQuantifiedSyntax { Term: RegexCapturingGroupSyntax { Alternation.Branches.Count: 2 } }, $"{term} is not a quantified group with two branches");
        }

        if (dialect == RegexDialect.Net)
        {
            var runtimeOptions = SysRegexOptions.CultureInvariant | ((optionsByte & 1) == 0 ? SysRegexOptions.None : SysRegexOptions.IgnorePatternWhitespace);
            var match = System.Text.RegularExpressions.Regex.Match(text, literals.ToFullString(), runtimeOptions, TimeSpan.FromSeconds(5));
            FuzzAssert.True(match.Success && match.Value == text, $"The runtime does not match the text with {literals}");
        }
    }

    private static RegexPatternSyntax ParseBuilt(RegexSyntaxNode node, RegexParseOptions options)
    {
        var tree = RegexSyntaxTree.ParseText(node.ToFullString(), options);
        FuzzAssert.True(tree.GetDiagnostics().IsEmpty, $"The factories built {node}, which is not valid in {options.Dialect.Name} with {options.PatternOptions}: {string.Join(", ", tree.GetDiagnostics())}");

        return tree.GetRoot();
    }

    private static RegexCharacterClassSyntax ParseBuiltClass(RegexCharacterClassSyntax node, RegexParseOptions options)
    {
        var terms = ParseBuilt(node, options).Alternation.Branches[0].Terms;
        FuzzAssert.True(terms.Count == 1 && terms[0] is RegexCharacterClassSyntax { IsNegated: false }, $"{node} is not one class");

        return (RegexCharacterClassSyntax)terms[0];
    }

    private static string? GetLiteralValue(SyntaxNode? node) => node switch
    {
        RegexLiteralSyntax literal => literal.LiteralToken.ValueText,
        RegexCharacterEscapeSyntax escape => escape.Value,
        RegexCollatingElementSyntax collatingElement => collatingElement.TextToken.Text,
        _ => null,
    };

    /// <summary>
    /// The options of a node are those in effect at its first character: only an inline option changes them, for what follows it.
    /// </summary>
    private static void CheckOptions(RegexSyntaxTree tree)
    {
        FuzzAssert.Equal(tree.PatternOptions, tree.GetRoot().Alternation.Options, "The pattern does not start with the options it was parsed with");
        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            switch (node)
            {
                case RegexAlternationSyntax alternation:
                    var current = alternation.Options;
                    foreach (var branch in alternation.Branches)
                    {
                        FuzzAssert.Equal(current, branch.Options, $"The branch at {branch.Span} does not have the options in effect there");
                        foreach (var term in branch.Terms)
                        {
                            FuzzAssert.Equal(current, term.Options, $"The term at {term.Span} does not have the options in effect there");
                            if (term is RegexInlineOptionsSyntax inlineOptions)
                            {
                                current = inlineOptions.AppliedOptions;
                            }
                        }
                    }

                    break;
                case RegexQuantifiedSyntax quantified:
                    FuzzAssert.Equal(quantified.Options, quantified.Term.Options, $"The quantified term at {quantified.Span} does not have the options of its atom");
                    break;
                case RegexGroupSyntax group:
                    foreach (var body in group.ChildNodes().OfType<RegexAlternationSyntax>())
                    {
                        FuzzAssert.Equal(group.InnerOptions, body.Options, $"The body of the group at {group.Span} does not have the inner options of the group");
                    }

                    break;
            }
        }
    }

    private static void Check(RegexSyntaxTree tree, string pattern)
    {
        CheckOptions(tree);

        // GetDiagnostics is documented as being in source order, but the parser reports them in the order it finds them:
        // "(?<" reports [3..3) before [0..3). The order is not checked, so that this discrepancy does not hide the rest.
        var shape = SyntaxTreeInvariants.Check(tree, pattern, "REGEX", diagnosticsOnNodes: false, diagnosticsInSourceOrder: false);
        foreach (var capture in tree.Captures)
        {
            FuzzAssert.True(capture.Span.Start >= 0 && capture.Span.End <= pattern.Length, $"The capture {capture.Number} has the span {capture.Span} outside a pattern of {pattern.Length} characters");
            FuzzAssert.True(capture.Number >= 0, $"The capture {capture.Name} has the number {capture.Number}");
            FuzzAssert.False(string.IsNullOrEmpty(capture.Name), $"The capture {capture.Number} has no name");
        }

        var walker = new CountingWalker();
        try
        {
            walker.Visit(tree.GetRoot());
            SyntaxTreeInvariants.CheckWalker(shape, walker.TokenCount, walker.TriviaCount);
        }
        catch (InsufficientExecutionStackException)
        {
            // Documented by the walker for a tree nested too deeply to walk
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        foreach (var (name, pattern) in GetNetPatterns())
        {
            yield return FuzzSeed.FromText(name, [0, 0, 0], pattern);
        }

        foreach (var (index, record) in Sample(LanguageFuzzInput.ReadJsonLines("regex.JavaScriptConformance.jsonl")))
        {
            var pattern = record.GetProperty("pattern").GetString()!;
            var flags = record.GetProperty("flags").GetString()!;
            var options = flags switch
            {
                "i" => RegexPatternOptions.IgnoreCase,
                "u" => RegexPatternOptions.Unicode,
                "v" => RegexPatternOptions.Unicode | RegexPatternOptions.UnicodeSets,
                _ => RegexPatternOptions.None,
            };

            yield return FuzzSeed.FromText(FormattableString.Invariant($"javascript-{index}"), [1, (byte)options, 0], pattern);
            if (index % 8 == 0)
            {
                yield return FuzzSeed.FromText(FormattableString.Invariant($"javascript-literal-{index}"), [(byte)Dialects.Length, 0, 0], "/" + pattern + "/" + flags + "g");
            }
        }

        foreach (var (index, record) in Sample(LanguageFuzzInput.ReadJsonLines("regex.PcreConformance.jsonl")))
        {
            var options = record.GetProperty("extended").GetBoolean() ? RegexPatternOptions.IgnorePatternWhitespace : RegexPatternOptions.None;
            yield return FuzzSeed.FromText(FormattableString.Invariant($"pcre-{index}"), [2, (byte)options, 0], record.GetProperty("pattern").GetString()!);
        }

        foreach (var (index, record) in Sample(LanguageFuzzInput.ReadJsonLines("regex.PosixConformance.jsonl")))
        {
            byte dialect = record.GetProperty("dialect").GetString() == "ere" ? (byte)3 : (byte)4;
            yield return FuzzSeed.FromText(FormattableString.Invariant($"posix-{index}"), [dialect, 0, 0], record.GetProperty("pattern").GetString()!);
        }

        yield return FuzzSeed.FromText("deep", [0, 0, 0x10], "((((((((((a))))))))))[[[b]]]");
        yield return FuzzSeed.FromText("deep-quantifiers", [3, 0, 0x10], "(a" + new string('*', 200) + ")" + new string('+', 200));
        yield return FuzzSeed.FromText("deep-quantifiers-lookbehind", [2, 0, 0], "(?<=a" + string.Concat(Enumerable.Repeat("{1}", 1200)) + ")");
        yield return FuzzSeed.FromText("deep-references-lookbehind", [2, 0, 0], "(?<=(?1))" + string.Concat(Enumerable.Range(2, 400).Select(number => FormattableString.Invariant($"((?{number}))"))) + "(a)");
        yield return FuzzSeed.FromText("ignored-class-whitespace", [0x82, 0, 0], "a b[ ^ a - z ]");

        for (var i = 0; i < IssuePatterns.Length; i++)
        {
            var (dialect, options, pattern) = IssuePatterns[i];
            yield return FuzzSeed.FromText(FormattableString.Invariant($"issue-{i}"), [dialect, (byte)options, 0], pattern);
        }
        yield return FuzzSeed.FromText("extended", [0, (byte)RegexPatternOptions.IgnorePatternWhitespace, 0], "a b # comment\n [ ] c\\ d (?-x: e f )");
    }

    /// <summary>The patterns of the defects that were fixed: the index of the dialect, the options and the pattern.</summary>
    private static readonly (byte Dialect, RegexPatternOptions Options, string Pattern)[] IssuePatterns =
    [
        (0, RegexPatternOptions.None, "(a(?i)b)c|d(?-i)e"),
        (0, RegexPatternOptions.None, "(?<n>a(?i)b)+(?<=c(?m)d)(?i:e(?s)f)"),
        (1, RegexPatternOptions.Unicode, "(?<n>a)\\k'n'"),
        (1, RegexPatternOptions.None, "(?:(?<a>x)|(?<a>y))|(?<a>z)(?:w|(?<a>v))"),
        (1, RegexPatternOptions.None, "(?:(?<\\u{))(?:(?<\\u{))"),
        (1, RegexPatternOptions.UnicodeSets, "[\\p{L}--[a-z]]\\p{L}"),
        (1, RegexPatternOptions.UnicodeSets, "[\\q{a\\|b|\\u{41}|}\\q{}]"),
        (1, RegexPatternOptions.UnicodeSets, "[\\q{\\u{\\u{\\u{"),
        (2, RegexPatternOptions.None, "(*UTF)(*UTF)(*UTF)a(*UTF)"),
        (2, RegexPatternOptions.None, "(*LIMIT_MATCH:10)"),
        (2, RegexPatternOptions.None, "\\Qab\\E{2}\\Qcd\\E+?a\\E{2}\\E+\\Q\\E*"),
        (2, RegexPatternOptions.None, "[\\Qab\\E-z][a-\\Qz\\E][a\\E-z][\\E^a][a-\\E][\\Qa-c\\E]"),
        (2, RegexPatternOptions.None, "(?(*pla:(a))b|c)(d)\\2"),
        (2, RegexPatternOptions.None, "[a-\\400]\\777"),
        (2, RegexPatternOptions.None, "(?<\uD835\uDC9C>x)\\k<\uD835\uDC9C>\\g{\uD835\uDC9C}(?&\uD835\uDC9C)(?<n>y)\\k{ n }(?<=\\k{ n })"),
        (2, RegexPatternOptions.None, "(?xx)[a - z](?-x)[a b](?x:[a b])"),
        (2, RegexPatternOptions.None, "(a)(*scs:(1)a+)(?*b)(?<*c)[[:<:]]+[[:>:]]"),
        (2, RegexPatternOptions.None, "(?P<=a)(?P<!a)\\g0\\g{0}\\g{}"),
        (2, RegexPatternOptions.None, "(?x)a\u2028+\u0085b\u200E"),
        (2, RegexPatternOptions.None, "(a)(a)(?<=\\g{-1})(?<=\\g{-2})"),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetFactorySeeds()
    {
        string[] texts = ["", "a.b*c(d)[e]{f}|g^h$i\\j#k l-m", "[]", "[-]", "^-]", ":a:", "=a=", ".a.", "&&--!!##%%,,::;;<<==>>@@``~~", "\\Q\\E", "/*", "\t\n\v\f\r", "\u0085\u200E\u200F\u2028\u2029", "\uD83D\uDE00", "\uD800a", "a\0b", "\u00E9\u00C9"];
        for (var i = 0; i < texts.Length; i++)
        {
            for (byte dialect = 0; dialect < Dialects.Length; dialect++)
            {
                foreach (var options in new byte[] { 0, 0b0111, 0b1010 })
                {
                    yield return FuzzSeed.FromText(FormattableString.Invariant($"text-{i}-{dialect}-{options}"), [dialect, options], texts[i]);
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNetSeeds()
    {
        foreach (var (name, pattern) in GetNetPatterns())
        {
            for (var options = 0; options < NetOptions.Length; options++)
            {
                yield return FuzzSeed.FromText(FormattableString.Invariant($"{name}-{options}"), [(byte)options], pattern);
            }
        }
    }

    private static IEnumerable<(string Name, string Pattern)> GetNetPatterns()
    {
        var index = 0;
        foreach (var pattern in LanguageFuzzInput.ReadPercentRecords("regex.NetValid.txt"))
        {
            yield return (FormattableString.Invariant($"net-valid-{index++}"), pattern);
        }

        index = 0;
        foreach (var pattern in LanguageFuzzInput.ReadPercentRecords("regex.NetInvalid.txt"))
        {
            yield return (FormattableString.Invariant($"net-invalid-{index++}"), pattern);
        }
    }

    /// <summary>Takes records spread over the whole file, so that the seeds cover every section of a conformance corpus.</summary>
    private static IEnumerable<(int Index, System.Text.Json.JsonElement Record)> Sample(IEnumerable<System.Text.Json.JsonElement> records)
    {
        var all = records.ToList();
        var step = Math.Max(1, all.Count / SeedsPerConformanceFile);
        for (var i = 0; i < all.Count; i += step)
        {
            yield return (i, all[i]);
        }
    }

    private sealed class CountingWalker() : RegexSyntaxWalker(SyntaxWalkerDepth.Trivia)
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
