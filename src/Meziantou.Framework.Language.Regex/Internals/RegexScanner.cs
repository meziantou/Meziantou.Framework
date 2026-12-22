// Portions of this file are derived from dotnet/runtime, licensed to the .NET Foundation under the MIT license.
// See THIRD-PARTY-NOTICES.md in the project root.
//
// Source: src/libraries/System.Text.RegularExpressions/src/System/Text/RegularExpressions/RegexParser.cs
// Commit: 5ec6efc171b19c0e2d591fbd451920e8f43a1552
// Permalink: https://github.com/dotnet/runtime/blob/5ec6efc171b19c0e2d591fbd451920e8f43a1552/src/libraries/System.Text.RegularExpressions/src/System/Text/RegularExpressions/RegexParser.cs
//
// Changes: ScanBlank becomes ScanTrivia, which produces trivia and diagnostics instead of only advancing a position.

using Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Language.Regex.Internals;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Regex.Syntax.InternalSyntax;

/// <summary>Reads a pattern one character at a time and turns spans of it into tokens and trivia.</summary>
/// <remarks>
/// <para>
/// The scanner holds the one invariant the whole library rests on: <see cref="Position"/> is the first character that
/// no token and no trivia has claimed yet, and a token is always built by slicing the text between a remembered start
/// and the current position. A span can therefore never disagree with the text it came from.
/// </para>
/// <para>
/// Trivia is peeked before it is claimed, because whitespace in front of a construct belongs to whatever comes next,
/// which may be the caller's <c>)</c> rather than an atom of the current sequence.
/// </para>
/// </remarks>
internal sealed class RegexScanner
{
    private static readonly int SyntaxKindCount = (int)Enum.GetValues<SyntaxKind>().Max() + 1;

    // The tokens without trivia of one ASCII character, and of a backslash followed by one ASCII character, by kind then
    // character: the trees of every pattern share them. The arrays of a kind are created on first use.
    private static readonly GreenToken?[]?[] SharedCharacterTokens = new GreenToken?[]?[SyntaxKindCount];
    private static readonly GreenToken?[]?[] SharedEscapeTokens = new GreenToken?[]?[SyntaxKindCount];

    private readonly List<Diagnostic> _diagnostics;

    // A peek is cached so that asking twice costs nothing and, more importantly, does not report the diagnostics of an
    // unterminated comment twice. The cache is keyed on the options as well as the position: an inline option setter
    // changes whether whitespace is trivia without the position moving.
    private int _triviaStart = -1;
    private int _triviaEnd;
    private RegexPatternOptions _triviaOptions;
    private bool _triviaIgnoresEmptyQuotes;
    private List<GreenNode?>? _triviaCache;
    private List<Diagnostic>? _triviaDiagnostics;

    public RegexScanner(SourceText source, List<Diagnostic> diagnostics)
    {
        Source = source;
        Text = source.Text;
        _diagnostics = diagnostics;
    }

    public SourceText Source { get; }
    public string Text { get; }

    /// <summary>The first character not yet claimed by a token or by trivia.</summary>
    public int Position { get; set; }

    public bool IsAtEnd => Position >= Text.Length;

    /// <summary>The character at the reading position, or <c>'\0'</c> at the end of the pattern.</summary>
    public char Current => Position < Text.Length ? Text[Position] : '\0';

    public char Peek(int offset = 1)
    {
        var index = Position + offset;

        return index >= 0 && index < Text.Length ? Text[index] : '\0';
    }

    public char CharAt(int index) => index >= 0 && index < Text.Length ? Text[index] : '\0';

    public void AddDiagnostic(TextSpan span, string id, string message) =>
        _diagnostics.Add(new Diagnostic(id, message, DiagnosticSeverity.Error, new Location(span, Source)));

    /// <summary>Builds a token covering the text from <paramref name="start"/> to the reading position.</summary>
    /// <remarks>
    /// The token records its width, not where it is. Its position comes from where it ends up in the tree, which is
    /// what lets the same token stand at more than one place.
    /// </remarks>
    public ScannedToken Token(SyntaxKind kind, int start, GreenNode? leadingTrivia = null, string? valueText = null)
    {
        var green = leadingTrivia is null && valueText is null ? GetSharedToken(kind, start) : null;

        return new(green ?? SyntaxFactory.Token(kind, Text[start..Position], leadingTrivia, valueText), start, Position);
    }

    /// <summary>
    /// Returns the token every tree shares for a one-character token, such as <c>(</c>, <c>*</c> or <c>a</c>, or for an
    /// escape of one character, such as <c>\d</c>, or <see langword="null"/> for any other text.
    /// </summary>
    /// <remarks>
    /// Sharing is safe because a green token has no position or parent: the red token wrapping it gets its position
    /// from where it stands in the tree, and two red tokens are equal only when their positions are too. A replacement
    /// is keyed on the red token, that is on the green token and its position, so replacing one <c>(</c> leaves the
    /// others alone. Only tokens without trivia and without a value text are shared, so a
    /// shared token is exactly the one <see cref="SyntaxFactory.Token"/> would have built.
    /// </remarks>
    private GreenToken? GetSharedToken(SyntaxKind kind, int start)
    {
        GreenToken?[]?[] table;
        char c;
        switch (Position - start)
        {
            case 1 when Text[start] is var single && char.IsAscii(single):
                table = SharedCharacterTokens;
                c = single;
                break;

            case 2 when Text[start] is '\\' && Text[start + 1] is var escaped && char.IsAscii(escaped):
                table = SharedEscapeTokens;
                c = escaped;
                break;

            default:
                return null;
        }

        var tokens = Volatile.Read(ref table[(int)kind]);
        if (tokens is null)
        {
            tokens = new GreenToken?[128];
            tokens = Interlocked.CompareExchange(ref table[(int)kind], tokens, comparand: null) ?? tokens;
        }

        if (Volatile.Read(ref tokens[c]) is not { } token)
        {
            token = SyntaxFactory.Token(kind, Text[start..Position]);
            token = Interlocked.CompareExchange(ref tokens[c], token, comparand: null) ?? token;
        }

        return token;
    }

    /// <summary>Builds a zero-width token standing in for one the source did not contain.</summary>
    public ScannedToken MissingToken(SyntaxKind kind, GreenNode? leadingTrivia = null)
        => new(SyntaxFactory.MissingToken(kind, leadingTrivia), Position, Position);

    /// <summary>
    /// The length of the PCRE quote at <paramref name="position"/> that quotes nothing: <c>\Q\E</c>, or an <c>\E</c> that
    /// closes nothing. Returns 0 when there is none.
    /// </summary>
    public int EmptyQuoteLength(int position)
    {
        if (CharAt(position) != '\\')
            return 0;

        if (CharAt(position + 1) == 'E')
            return 2;

        return Text.AsSpan(position).StartsWith("\\Q\\E", StringComparison.Ordinal) ? 4 : 0;
    }

    /// <summary>Reports where the trivia at the reading position ends, without claiming it.</summary>
    /// <param name="options">The options in effect, which decide whether whitespace is trivia.</param>
    /// <param name="dialect">The dialect of the pattern.</param>
    /// <param name="ignoresEmptyQuotes">
    /// Whether a quote that quotes nothing (see <see cref="EmptyQuoteLength"/>) is trivia, as it is between a term and its quantifier.
    /// </param>
    public int PeekTriviaEnd(RegexPatternOptions options, RegexDialect dialect, bool ignoresEmptyQuotes = false)
    {
        EnsureTrivia(options, dialect, ignoresEmptyQuotes);

        return _triviaEnd;
    }

    /// <summary>Claims the trivia at the reading position and reports whatever went wrong inside it.</summary>
    public GreenNode? TakeTrivia(RegexPatternOptions options, RegexDialect dialect, bool ignoresEmptyQuotes = false)
    {
        EnsureTrivia(options, dialect, ignoresEmptyQuotes);
        Position = _triviaEnd;

        if (_triviaDiagnostics is not null)
        {
            _diagnostics.AddRange(_triviaDiagnostics);
        }

        var trivia = _triviaCache is null ? null : SyntaxFactory.List(_triviaCache.ToArray());
        _triviaStart = -1;
        _triviaCache = null;
        _triviaDiagnostics = null;

        return trivia;
    }

    private void EnsureTrivia(RegexPatternOptions options, RegexDialect dialect, bool ignoresEmptyQuotes)
    {
        if (_triviaStart == Position && _triviaOptions == options && _triviaIgnoresEmptyQuotes == ignoresEmptyQuotes)
            return;

        _triviaStart = Position;
        _triviaOptions = options;
        _triviaIgnoresEmptyQuotes = ignoresEmptyQuotes;
        _triviaCache = null;
        _triviaDiagnostics = null;
        _triviaEnd = ScanTrivia(Position, options, dialect, ignoresEmptyQuotes);
    }

    /// <summary>Scans the trivia starting at <paramref name="start"/> and returns where it ends.</summary>
    /// <remarks>
    /// Ported from the engine's <c>ScanBlank</c>, with its two conditions kept as they are. PCRE ignores more characters. Whitespace and <c>#</c>
    /// comments are trivia only in extended mode, but a <c>(?#…)</c> comment is trivia in every mode, which is why its
    /// test is the <c>else</c> of the extended-mode one rather than nested inside it. A <c>#</c> comment ends at a line
    /// feed and does not include it, so the line feed is picked up by the whitespace pass on the next turn.
    /// </remarks>
    private int ScanTrivia(int start, RegexPatternOptions options, RegexDialect dialect, bool ignoresEmptyQuotes)
    {
        var isPcre = dialect.Family == RegexDialectFamily.Pcre;
        var extendedOptions = isPcre
            ? RegexPatternOptions.IgnorePatternWhitespace | RegexPatternOptions.IgnoreClassWhitespace
            : RegexPatternOptions.IgnorePatternWhitespace;
        var extended = (options & extendedOptions) != RegexPatternOptions.None &&
            dialect.HasFeature(RegexDialectFeatures.IgnorePatternWhitespace);
        var comments = dialect.HasFeature(RegexDialectFeatures.CommentGroups);
        var position = start;

        while (true)
        {
            if (extended)
            {
                var whitespaceStart = position;
                while (position < Text.Length && (RegexCharacterTables.IsSpace(Text[position]) || (isPcre && RegexCharacterTables.IsPcreUnicodeSpace(Text[position]))))
                {
                    position++;
                }

                if (position > whitespaceStart)
                {
                    Add(SyntaxFactory.Trivia(SyntaxKind.WhitespaceTrivia, Text[whitespaceStart..position]));
                }
            }

            if (extended && position < Text.Length && Text[position] == '#')
            {
                var commentStart = position;
                var lineFeed = Text.AsSpan(position).IndexOf('\n');
                position = lineFeed < 0 ? Text.Length : position + lineFeed;

                Add(SyntaxFactory.Trivia(SyntaxKind.PatternCommentTrivia, Text[commentStart..position]));
            }
            else if (comments && position + 2 < Text.Length && Text[position + 2] == '#' && Text[position + 1] == '?' && Text[position] == '(')
            {
                var commentStart = position;
                var closeParen = Text.AsSpan(position).IndexOf(')');
                if (closeParen < 0)
                {
                    position = Text.Length;
                    AddDiagnosticToPeek(TextSpan.FromBounds(commentStart, position), RegexDiagnosticIds.UnterminatedComment, "Unterminated '(?#' comment: expected ')'.");
                }
                else
                {
                    position += closeParen + 1;
                }

                Add(SyntaxFactory.Trivia(SyntaxKind.InlineCommentTrivia, Text[commentStart..position]));
            }
            else if (ignoresEmptyQuotes && EmptyQuoteLength(position) is var length && length > 0)
            {
                Add(SyntaxFactory.Trivia(SyntaxKind.IgnoredQuoteTrivia, Text.Substring(position, length)));
                position += length;
            }
            else
            {
                break;
            }
        }

        return position;

        void Add(GreenNode trivia)
        {
            _triviaCache ??= [];
            _triviaCache.Add(trivia);
        }
    }

    private void AddDiagnosticToPeek(TextSpan span, string id, string message)
    {
        _triviaDiagnostics ??= [];
        _triviaDiagnostics.Add(new Diagnostic(id, message, DiagnosticSeverity.Error, new Location(span, Source)));
    }
}
