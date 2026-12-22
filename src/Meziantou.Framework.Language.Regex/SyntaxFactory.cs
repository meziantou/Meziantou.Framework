using Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Language.Regex.Internals;
using Green = Meziantou.Framework.Language.Regex.Syntax.InternalSyntax;

namespace Meziantou.Framework.Language.Regex;

/// <summary>Builds regular-expression syntax nodes programmatically.</summary>
/// <remarks>
/// A node built here carries no source position and no trivia, which is what makes it usable as a replacement:
/// replacing a node keeps the whitespace in front of it precisely because the replacement brought none of its own.
/// A node built here also reports <see cref="RegexPatternOptions.None"/>, because it was never read under any.
/// </remarks>
public static partial class SyntaxFactory
{
    /// <summary>Creates a token of the given kind and text.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxToken Token(SyntaxKind kind, string text, string? valueText = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new SyntaxToken(parent: null, Green.SyntaxFactory.Token(kind, text, leadingTrivia: null, valueText), position: 0, index: 0);
    }

    /// <summary>Creates a zero-width token standing in for one a pattern does not have.</summary>
    public static SyntaxToken MissingToken(SyntaxKind kind) => new(parent: null, Green.SyntaxFactory.MissingToken(kind), position: 0, index: 0);

    /// <summary>Creates trivia of the given kind and text.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxTrivia Trivia(SyntaxKind kind, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new SyntaxTrivia(default, Green.SyntaxFactory.Trivia(kind, text), position: 0, index: 0);
    }

    /// <summary>Creates a literal that matches <paramref name="value"/> exactly, escaping it where the dialect needs it.</summary>
    /// <remarks>
    /// The literal is for use outside a character class, where the characters that need an escape are not the same: see
    /// <see cref="ClassLiteral"/>. A JavaScript literal is valid whatever the flags of the pattern.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="dialect"/> is <see langword="null"/>.</exception>
    public static RegexAtomSyntax Literal(char value, RegexDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);

        if (dialect.Family == RegexDialectFamily.JavaScript)
            return JavaScriptLiteral(value);

        return NeedsEscape(value, dialect) ? Escape(value, $"\\{value}") : Unescaped(value);
    }

    /// <summary>
    /// Creates a member of a character class that matches <paramref name="value"/> exactly, escaping it where the dialect needs
    /// it.
    /// </summary>
    /// <remarks>
    /// The member may stand anywhere in the class, and may start or end a range. In a POSIX bracket expression a backslash is
    /// an ordinary character, so the characters that mean something there are written as collating symbols, such as <c>[.].]</c>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="dialect"/> is <see langword="null"/>.</exception>
    public static RegexSyntaxNode ClassLiteral(char value, RegexDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);

        return dialect.Family switch
        {
            // "[:" is here because an expression such as "[:a:]" is rejected as a misplaced class
            RegexDialectFamily.Posix => value is ']' or '[' or '^' or '-' or ':'
                ? CollatingElement(Token(SyntaxKind.PosixClassStartToken, "[."), Token(SyntaxKind.PosixClassNameToken, value.ToString()), Token(SyntaxKind.PosixClassEndToken, ".]"), RegexPatternOptions.None)
                : Unescaped(value),

            // Doubled, these are operators or reserved under the "v" flag, which is the only one that lets a backslash escape them
            RegexDialectFamily.JavaScript when value is '&' or '!' or '#' or '%' or ',' or ':' or ';' or '<' or '=' or '>' or '@' or '`' or '~' => HexEscape(value),

            // An escaped dash never starts a range in .NET, unlike the dash written as a code
            RegexDialectFamily.Dotnet when value is '-' => HexEscape(value),

            // "[:a:]", "[=a=]" and "[.a.]" are errors in PCRE
            RegexDialectFamily.Pcre when value is ':' or '=' => Escape(value, $"\\{value}"),
            _ => Literal(value, dialect),
        };
    }

    private static RegexLiteralSyntax Unescaped(char value) => Literal(Token(SyntaxKind.LiteralToken, value.ToString()), RegexPatternOptions.None);

    private static RegexCharacterEscapeSyntax Escape(char value, string text) => CharacterEscape(Token(SyntaxKind.EscapeToken, text, value.ToString()), RegexPatternOptions.None);

    private static RegexCharacterEscapeSyntax HexEscape(char value) => Escape(value, FormattableString.Invariant($"\\x{(int)value:X2}"));

    /// <summary>Creates a JavaScript literal.</summary>
    /// <remarks>
    /// With the <c>u</c> and <c>v</c> flags a backslash may only escape the syntax characters and <c>/</c>, so the others that need
    /// an escape are written as a code. A line terminator cannot appear in a pattern written as <c>/…/</c>, even after a
    /// backslash.
    /// </remarks>
    private static RegexAtomSyntax JavaScriptLiteral(char value) => value switch
    {
        '^' or '$' or '\\' or '.' or '*' or '+' or '?' or '(' or ')' or '[' or ']' or '{' or '}' or '|' or '/' => Escape(value, $"\\{value}"),
        '\n' => Escape(value, "\\n"),
        '\r' => Escape(value, "\\r"),
        '\u2028' or '\u2029' => Escape(value, FormattableString.Invariant($"\\u{(int)value:X4}")),
        '-' => HexEscape(value),
        _ => Unescaped(value),
    };

    /// <summary>Creates a sequence that matches <paramref name="value"/> literally, escaping every character that needs it.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> or <paramref name="dialect"/> is <see langword="null"/>.</exception>
    public static RegexSequenceSyntax LiteralText(string value, RegexDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(dialect);

        var terms = new List<RegexTermSyntax>(value.Length);
        foreach (var character in value)
        {
            terms.Add(Literal(character, dialect));
        }

        return Sequence(terms);
    }

    /// <summary>Creates <c>.</c>, which matches any character.</summary>
    public static RegexAnyCharacterSyntax AnyCharacter() => AnyCharacter(Token(SyntaxKind.DotToken, "."), RegexPatternOptions.None);

    /// <summary>Creates an anchor such as <c>^</c> or <c>\b</c>.</summary>
    public static RegexAnchorSyntax Anchor(RegexAnchorKind kind)
    {
        var text = kind switch
        {
            RegexAnchorKind.Caret => "^",
            RegexAnchorKind.Dollar => "$",
            RegexAnchorKind.StartOfInput => "\\A",
            RegexAnchorKind.EndOfInputBeforeFinalLineBreak => "\\Z",
            RegexAnchorKind.EndOfInput => "\\z",
            RegexAnchorKind.ContiguousMatch => "\\G",
            RegexAnchorKind.NonWordBoundary => "\\B",
            RegexAnchorKind.KeepOut => "\\K",
            RegexAnchorKind.StartOfWord => "\\<",
            RegexAnchorKind.EndOfWord => "\\>",
            _ => "\\b",
        };

        return Anchor(Token(SyntaxKind.AnchorToken, text), RegexPatternOptions.None);
    }

    /// <summary>Creates a shorthand class escape such as <c>\d</c>.</summary>
    public static RegexCharacterClassEscapeSyntax ClassEscape(char letter)
        => CharacterClassEscape(Token(SyntaxKind.ClassEscapeToken, $"\\{letter}"), RegexPatternOptions.None);

    /// <summary>Creates an alternation from its branches, putting a <c>|</c> between them.</summary>
    /// <remarks>A POSIX basic expression separates its branches with <c>\|</c>: use the overload that takes the dialect.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="branches"/> is <see langword="null"/>.</exception>
    public static RegexAlternationSyntax Alternation(params IEnumerable<RegexSequenceSyntax> branches) => Alternation(branches, "|");

    /// <summary>Creates an alternation from its branches, with the separator of the dialect between them.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="dialect"/> or <paramref name="branches"/> is <see langword="null"/>.</exception>
    public static RegexAlternationSyntax Alternation(RegexDialect dialect, params IEnumerable<RegexSequenceSyntax> branches)
    {
        ArgumentNullException.ThrowIfNull(dialect);

        return Alternation(branches, Delimiter("|", dialect));
    }

    /// <summary>
    /// Spells a delimiter the way <paramref name="dialect"/> does: a POSIX basic expression puts a backslash in front of those that
    /// are ordinary characters without one.
    /// </summary>
    private static string Delimiter(string text, RegexDialect dialect) => dialect.HasFeature(RegexDialectFeatures.EscapedGroupDelimiters) ? $"\\{text}" : text;

    private static RegexAlternationSyntax Alternation(IEnumerable<RegexSequenceSyntax> branches, string separator)
    {
        ArgumentNullException.ThrowIfNull(branches);

        var items = new List<SyntaxNodeOrToken>();
        foreach (var branch in branches)
        {
            if (items.Count > 0)
            {
                items.Add(Token(SyntaxKind.BarToken, separator));
            }

            items.Add(branch);
        }

        return Alternation(new SeparatedSyntaxList<RegexSequenceSyntax>(new SyntaxNodeOrTokenList(items)), RegexPatternOptions.None);
    }

    /// <summary>Creates a sequence from its terms.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="terms"/> is <see langword="null"/>.</exception>
    public static RegexSequenceSyntax Sequence(params IEnumerable<RegexTermSyntax> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);

        return Sequence(new SyntaxList<RegexTermSyntax>(terms), RegexPatternOptions.None);
    }

    /// <summary>Wraps <paramref name="alternation"/> in a capturing group.</summary>
    /// <remarks>A POSIX basic expression writes a group as <c>\(…\)</c>: use the overload that takes the dialect.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="alternation"/> is <see langword="null"/>.</exception>
    public static RegexCapturingGroupSyntax Group(RegexAlternationSyntax alternation, int number = 0) => Group(alternation, "(", ")", number);

    /// <summary>Wraps <paramref name="alternation"/> in a capturing group, with the delimiters of the dialect.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="alternation"/> or <paramref name="dialect"/> is <see langword="null"/>.</exception>
    public static RegexCapturingGroupSyntax Group(RegexAlternationSyntax alternation, RegexDialect dialect, int number = 0)
    {
        ArgumentNullException.ThrowIfNull(dialect);

        return Group(alternation, Delimiter("(", dialect), Delimiter(")", dialect), number);
    }

    private static RegexCapturingGroupSyntax Group(RegexAlternationSyntax alternation, string open, string close, int number)
    {
        ArgumentNullException.ThrowIfNull(alternation);

        return CapturingGroup(
            Token(SyntaxKind.OpenParenToken, open),
            alternation,
            Token(SyntaxKind.CloseParenToken, close),
            RegexPatternOptions.None,
            RegexPatternOptions.None,
            number);
    }

    /// <summary>Wraps <paramref name="alternation"/> in a non-capturing group, <c>(?:…)</c>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="alternation"/> is <see langword="null"/>.</exception>
    public static RegexNonCapturingGroupSyntax NonCapturingGroup(RegexAlternationSyntax alternation)
    {
        ArgumentNullException.ThrowIfNull(alternation);

        return NonCapturingGroup(
            Token(SyntaxKind.OpenParenToken, "("),
            Token(SyntaxKind.GroupKindToken, "?:"),
            alternation,
            Token(SyntaxKind.CloseParenToken, ")"),
            RegexPatternOptions.None,
            RegexPatternOptions.None);
    }

    /// <summary>Applies <c>*</c>, <c>+</c>, or <c>?</c> to <paramref name="atom"/>.</summary>
    /// <remarks>
    /// A POSIX basic expression spells two of the operators <c>\+</c> and <c>\?</c>: use the overload that takes the dialect.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="atom"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="quantifier"/> is not one of the three operators.</exception>
    public static RegexQuantifiedSyntax Quantified(RegexAtomSyntax atom, char quantifier, RegexQuantifierMode mode = RegexQuantifierMode.Greedy)
        => Quantified(atom, quantifier, quantifier.ToString(), mode);

    /// <summary>Applies <c>*</c>, <c>+</c>, or <c>?</c> to <paramref name="atom"/>, spelled the way the dialect does.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="atom"/> or <paramref name="dialect"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="quantifier"/> is not one of the three operators.</exception>
    /// <exception cref="ArgumentException">The dialect has no quantifier of this <paramref name="mode"/>.</exception>
    public static RegexQuantifiedSyntax Quantified(RegexAtomSyntax atom, char quantifier, RegexDialect dialect, RegexQuantifierMode mode = RegexQuantifierMode.Greedy)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        EnsureHasMode(dialect, mode);

        return Quantified(atom, quantifier, quantifier == '*' ? "*" : Delimiter(quantifier.ToString(), dialect), mode);
    }

    private static void EnsureHasMode(RegexDialect dialect, RegexQuantifierMode mode)
    {
        var hasMode = mode switch
        {
            RegexQuantifierMode.Lazy => dialect.HasFeature(RegexDialectFeatures.LazyQuantifiers),
            RegexQuantifierMode.Possessive => dialect.HasFeature(RegexDialectFeatures.PossessiveQuantifiers),
            _ => true,
        };

        if (!hasMode)
            throw new ArgumentException($"The {dialect.Name} dialect has no {(mode == RegexQuantifierMode.Lazy ? "lazy" : "possessive")} quantifiers.", nameof(mode));
    }

    private static RegexQuantifiedSyntax Quantified(RegexAtomSyntax atom, char quantifier, string text, RegexQuantifierMode mode)
    {
        ArgumentNullException.ThrowIfNull(atom);

        // Anything else would be written into the node's text and reparse as a literal, so the node would not describe
        // the pattern it claims to.
        var kind = quantifier switch
        {
            '*' => SyntaxKind.AsteriskToken,
            '+' => SyntaxKind.PlusToken,
            '?' => SyntaxKind.QuestionToken,
            _ => throw new ArgumentOutOfRangeException(nameof(quantifier), quantifier, "A quantifier operator must be '*', '+', or '?'."),
        };

        var operatorNode = SimpleQuantifier(Token(kind, text), Modifier(mode), RegexPatternOptions.None);

        return Quantified(atom, operatorNode, RegexPatternOptions.None);
    }

    /// <summary>Applies a <c>{n,m}</c> bound to <paramref name="atom"/>. Pass <see langword="null"/> for an unbounded maximum.</summary>
    /// <remarks>A POSIX basic expression writes a bound as <c>\{n,m\}</c>: use the overload that takes the dialect.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="atom"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="min"/> is negative, or <paramref name="max"/> is below it.</exception>
    public static RegexQuantifiedSyntax Quantified(RegexAtomSyntax atom, int min, int? max, RegexQuantifierMode mode = RegexQuantifierMode.Greedy)
        => Quantified(atom, min, max, "{", "}", mode);

    /// <summary>
    /// Applies a bound to <paramref name="atom"/>, with the delimiters of the dialect. Pass <see langword="null"/> for an unbounded
    /// maximum.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="atom"/> or <paramref name="dialect"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="min"/> is negative, or <paramref name="max"/> is below it.</exception>
    /// <exception cref="ArgumentException">The dialect has no quantifier of this <paramref name="mode"/>.</exception>
    public static RegexQuantifiedSyntax Quantified(RegexAtomSyntax atom, int min, int? max, RegexDialect dialect, RegexQuantifierMode mode = RegexQuantifierMode.Greedy)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        EnsureHasMode(dialect, mode);

        return Quantified(atom, min, max, Delimiter("{", dialect), Delimiter("}", dialect), mode);
    }

    private static RegexQuantifiedSyntax Quantified(RegexAtomSyntax atom, int min, int? max, string open, string close, RegexQuantifierMode mode)
    {
        ArgumentNullException.ThrowIfNull(atom);
        ArgumentOutOfRangeException.ThrowIfNegative(min);

        var minToken = Token(SyntaxKind.NumberToken, FormatCount(min));
        var commaToken = default(SyntaxToken);
        var maxToken = default(SyntaxToken);
        if (max != min)
        {
            commaToken = Token(SyntaxKind.CommaToken, ",");
            if (max is { } bound)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(bound, min, nameof(max));
                maxToken = Token(SyntaxKind.NumberToken, FormatCount(bound));
            }
        }

        var quantifier = RangeQuantifier(
            Token(SyntaxKind.OpenBraceToken, open),
            minToken,
            commaToken,
            maxToken,
            Token(SyntaxKind.CloseBraceToken, close),
            Modifier(mode),
            RegexPatternOptions.None);

        return Quantified(atom, quantifier, RegexPatternOptions.None);
    }

    /// <summary>Creates a character class from its members.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="members"/> is <see langword="null"/>.</exception>
    public static RegexCharacterClassSyntax CharacterClass(bool negated, params IEnumerable<RegexSyntaxNode> members)
    {
        ArgumentNullException.ThrowIfNull(members);

        return CharacterClass(
            Token(SyntaxKind.OpenBracketToken, "["),
            negated ? Token(SyntaxKind.CaretToken, "^") : default,
            new SyntaxList<RegexSyntaxNode>(members),
            Token(SyntaxKind.CloseBracketToken, "]"),
            RegexPatternOptions.None);
    }

    /// <summary>Creates a range such as <c>a-z</c>, for use inside a character class.</summary>
    /// <remarks>The ends are written the way <see cref="ClassLiteral"/> writes them.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="dialect"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="last"/> is below <paramref name="first"/>.</exception>
    public static RegexCharacterRangeSyntax CharacterRange(char first, char last, RegexDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentOutOfRangeException.ThrowIfLessThan(last, first);

        return CharacterRange(ClassLiteral(first, dialect), Token(SyntaxKind.HyphenToken, "-"), ClassLiteral(last, dialect), RegexPatternOptions.None);
    }

    /// <summary>Returns the immutable token behind <paramref name="token"/>, or a missing one when it is absent.</summary>
    internal static GreenNode Required(SyntaxToken token) => token.Node ?? Green.SyntaxFactory.MissingToken(SyntaxKind.None);

    private static SyntaxToken Modifier(RegexQuantifierMode mode) => mode switch
    {
        RegexQuantifierMode.Lazy => Token(SyntaxKind.QuestionToken, "?"),
        RegexQuantifierMode.Possessive => Token(SyntaxKind.PlusToken, "+"),
        _ => default,
    };

    private static string FormatCount(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Returns whether a character has to be escaped to match itself in this dialect.</summary>
    /// <remarks>
    /// <para>
    /// Escaping is not a superset game: adding a backslash can <em>create</em> a construct. In POSIX basic expressions
    /// a bare <c>(</c> is already the literal and <c>\(</c> is what opens a group, so escaping it there would produce
    /// the opposite of what the caller asked for. The set therefore has to be chosen per dialect rather than by taking
    /// the union.
    /// </para>
    /// <para>
    /// The Perl-derived set is the engine's own table of characters that stop a run of ordinary text, plus <c>]</c>,
    /// <c>}</c>, and <c>-</c>, which are harmless outside a class but not inside one, and whitespace and <c>#</c>,
    /// which matter once extended mode is on. PCRE ignores a few characters outside ASCII in that mode too. JavaScript has its
    /// own rules, in <see cref="JavaScriptLiteral"/>.
    /// </para>
    /// </remarks>
    private static bool NeedsEscape(char value, RegexDialect dialect) => dialect.Family switch
    {
        // Basic expressions: the escaped forms are the constructs, so only the unescaped specials are escaped here.
        RegexDialectFamily.Posix when dialect.HasFeature(RegexDialectFeatures.EscapedGroupDelimiters) =>
            value is '.' or '*' or '[' or ']' or '^' or '$' or '\\',

        // Extended expressions have no backslash escapes beyond the specials themselves.
        RegexDialectFamily.Posix =>
            value is '.' or '*' or '+' or '?' or '[' or ']' or '(' or ')' or '{' or '}' or '|' or '^' or '$' or '\\',

        _ => RegexCharacterTables.IsSpecialOrSpace(value) || value is ']' or '}' or '-' ||
            (dialect.Family == RegexDialectFamily.Pcre && RegexCharacterTables.IsPcreUnicodeSpace(value)),
    };
}
