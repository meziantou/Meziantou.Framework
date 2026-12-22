using Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Language.Regex.Internals;

namespace Meziantou.Framework.Language.Regex.Syntax.InternalSyntax;

internal sealed partial class PcreRegexParser
{
    /// <summary>What a dash after the last member of a class means.</summary>
    private enum ClassRangeState
    {
        /// <summary>There is no member, or it is a range: the dash is an ordinary character.</summary>
        None,

        /// <summary>The member is a character: the dash starts a range, unless it ends the class.</summary>
        Character,

        /// <summary>The member is a class: the dash is an error, unless it ends the class.</summary>
        Class,
    }

    /// <summary>Whether spaces and tabs are insignificant in a class, as <c>(?xx)</c> makes them.</summary>
    private bool IgnoresClassWhitespace => (Options & RegexPatternOptions.IgnoreClassWhitespace) != RegexPatternOptions.None;

    /// <summary>Reads <c>[[:&lt;:]]</c> and <c>[[:&gt;:]]</c>, which assert the start and the end of a word.</summary>
    /// <remarks>PCRE takes them from the BSD libraries, and only in this exact form: <c>[[:&lt;:]a]</c> is an error.</remarks>
    private protected override RegexAnchorSyntax? TryParseBracketAnchor(GreenNode? leadingTrivia)
    {
        var start = Scanner.Position;
        var text = Text.AsSpan(start);
        if (!text.StartsWith("[[:<:]]", StringComparison.Ordinal) && !text.StartsWith("[[:>:]]", StringComparison.Ordinal))
            return null;

        Scanner.Position += "[[:<:]]".Length;

        return new RegexAnchorSyntax(Scanner.Token(SyntaxKind.AnchorToken, start, leadingTrivia), Options);
    }

    /// <summary>Reads the members of a class, from after the <c>[</c> through the <c>]</c>.</summary>
    /// <remarks>
    /// <para>
    /// PCRE ignores an <c>\E</c> that closes nothing, an empty <c>\Q\E</c> and, under <c>(?xx)</c>, spaces and tabs,
    /// wherever they are: <c>[a\E-\Q\Ez]</c> is <c>[a-z]</c>, and the <c>]</c> of <c>[\E]a]</c> is the first member. An
    /// ignored quote is a member of its own that matches nothing, except inside a range and in front of the <c>^</c>, where a
    /// member has no place: there it is trivia.
    /// </para>
    /// <para>
    /// A quote stands for the characters in it, so its last one may start a range and its first one may end a range. The quote is
    /// then split: <c>[\Qab\E-z]</c> is <c>\Qa</c> and the range from <c>b\E</c> to <c>z</c>.
    /// </para>
    /// </remarks>
    private protected override RegexCharacterClassSyntax ParseCharacterClassMembers(ScannedToken openBracketToken)
    {
        ReportPosixSyntaxOutsideClass(openBracketToken.Start);

        ScannedToken caretToken = default;
        var caretStart = SkipIgnoredInClass(Scanner.Position);
        if (Scanner.CharAt(caretStart) == '^')
        {
            var caretTrivia = CreateClassTrivia(Scanner.Position, caretStart);
            Scanner.Position = caretStart + 1;
            caretToken = Scanner.Token(SyntaxKind.CaretToken, caretStart, caretTrivia);
        }

        var members = new List<RegexSyntaxNode>();
        var state = ClassRangeState.None;
        var lastValue = 0;
        var lastMemberEnd = 0;
        var isFirst = true;
        ScannedToken closeBracketToken;

        while (true)
        {
            if (state != ClassRangeState.None)
            {
                var hyphenStart = SkipIgnoredInClass(Scanner.Position);
                var endStart = Scanner.CharAt(hyphenStart) == '-' ? SkipIgnoredInClass(hyphenStart + 1) : Text.Length;
                if (endStart < Text.Length && Text[endStart] != ']')
                {
                    if (state == ClassRangeState.Character)
                    {
                        ParseRange(hyphenStart, endStart);
                        continue;
                    }

                    // The dash is left where it is, so the rest of the class is read as if the range were not there.
                    var member = members[^1];
                    AddDiagnostic(
                        TextSpan.FromBounds(lastMemberEnd - member.Width, lastMemberEnd),
                        RegexDiagnosticIds.ShorthandClassInCharacterRange,
                        $"'{member}' cannot be the start of a character range.");
                }

                state = ClassRangeState.None;
            }

            var trivia = ParseIgnoredInClass(members);
            if (Scanner.IsAtEnd)
            {
                AddDiagnostic(
                    TextSpan.FromBounds(openBracketToken.Start, Scanner.Position),
                    RegexDiagnosticIds.UnterminatedBracket,
                    "Unterminated character class: expected ']'.");
                closeBracketToken = Scanner.MissingToken(SyntaxKind.CloseBracketToken, trivia);
                break;
            }

            if (Scanner.Current == ']' && !isFirst)
            {
                var closeStart = Scanner.Position;
                Scanner.Position++;
                closeBracketToken = Scanner.Token(SyntaxKind.CloseBracketToken, closeStart, trivia);
                break;
            }

            isFirst = false;
            if (IsAtQuote())
            {
                AddQuote(ParseQuotedLiteral(trivia));
            }
            else if (TryParsePosixBracket(trivia, out var bracket, out _))
            {
                members.Add(bracket);
                state = ClassRangeState.Class;
            }
            else
            {
                var element = ReadClassElement(trivia);
                members.Add(element.Node);
                state = element.IsClassEscape ? ClassRangeState.Class : ClassRangeState.Character;
                lastValue = element.Value;
            }

            lastMemberEnd = Scanner.Position;
        }

        return new RegexCharacterClassSyntax(openBracketToken, caretToken, SyntaxFactory.ListNode([.. members]), closeBracketToken, Options);

        bool IsAtQuote() => Scanner.Current == '\\' && Scanner.Peek() == 'Q';

        void AddQuote(RegexQuotedLiteralSyntax quote)
        {
            members.Add(quote);
            lastValue = LastCodePoint(quote.Text);
            state = ClassRangeState.Character;
        }

        void ParseRange(int hyphenStart, int endStart)
        {
            var start = members[^1];
            members.RemoveAt(members.Count - 1);
            if (start is RegexQuotedLiteralSyntax startQuote && startQuote.TrySplit(atEnd: true, out var beforeStart, out var lastCharacter))
            {
                members.Add(beforeStart);
                start = lastCharacter;
            }

            var hyphenTrivia = CreateClassTrivia(Scanner.Position, hyphenStart);
            Scanner.Position = hyphenStart + 1;
            var hyphenToken = Scanner.Token(SyntaxKind.HyphenToken, hyphenStart, hyphenTrivia);
            var endTrivia = CreateClassTrivia(Scanner.Position, endStart);
            Scanner.Position = endStart;

            RegexQuotedLiteralSyntax? afterEnd = null;
            RegexSyntaxNode end;
            int? endValue = null;
            if (IsAtQuote())
            {
                var quote = ParseQuotedLiteral(endTrivia);
                endValue = FirstCodePoint(quote.Text);
                end = quote.TrySplit(atEnd: false, out var firstCharacter, out afterEnd) ? firstCharacter : quote;
            }
            else if (TryParsePosixBracket(endTrivia, out var bracket, out _))
            {
                end = bracket;
            }
            else
            {
                var element = ReadClassElement(endTrivia);
                end = element.Node;
                endValue = element.IsClassEscape ? null : element.Value;
            }

            var range = new RegexCharacterRangeSyntax(start, hyphenToken, end, Options);
            var rangeEnd = Scanner.Position - (afterEnd?.FullWidth ?? 0);
            var span = TextSpan.FromBounds(rangeEnd - range.Width, rangeEnd);
            if (endValue is null)
            {
                AddDiagnostic(TextSpan.FromBounds(rangeEnd - end.Width, rangeEnd), RegexDiagnosticIds.ShorthandClassInCharacterRange, $"'{end}' cannot be an endpoint of a character range.");
            }
            else if (lastValue > endValue)
            {
                AddDiagnostic(span, RegexDiagnosticIds.ReversedCharacterRange, $"Character range '{range}' is reversed.");
            }

            members.Add(range);
            state = ClassRangeState.None;
            if (afterEnd is not null)
            {
                AddQuote(afterEnd);
            }

            lastMemberEnd = Scanner.Position;
        }
    }

    /// <summary>Returns the first position from <paramref name="position"/> that PCRE does not ignore in a class.</summary>
    private int SkipIgnoredInClass(int position)
    {
        while (IgnoredLengthInClass(position) is var length && length > 0)
        {
            position += length;
        }

        return position;
    }

    private int IgnoredLengthInClass(int position)
    {
        if (IgnoresClassWhitespace && Scanner.CharAt(position) is ' ' or '\t')
            return 1;

        return Scanner.EmptyQuoteLength(position);
    }

    /// <summary>Claims what PCRE ignores in a class, as trivia.</summary>
    private GreenNode? CreateClassTrivia(int start, int end)
    {
        if (start == end)
            return null;

        var trivia = new List<GreenNode?>();
        while (start < end)
        {
            var length = Scanner.EmptyQuoteLength(start);
            var kind = length > 0 ? SyntaxKind.IgnoredQuoteTrivia : SyntaxKind.WhitespaceTrivia;
            if (length == 0)
            {
                while (start + length < end && Text[start + length] is ' ' or '\t')
                {
                    length++;
                }
            }

            trivia.Add(SyntaxFactory.Trivia(kind, Text.Substring(start, length)));
            start += length;
        }

        return SyntaxFactory.List([.. trivia]);
    }

    /// <summary>
    /// Adds the quotes PCRE ignores to <paramref name="members"/>, and returns the whitespace that belongs to what follows
    /// them.
    /// </summary>
    private GreenNode? ParseIgnoredInClass(List<RegexSyntaxNode> members)
    {
        while (true)
        {
            var start = Scanner.Position;
            while (IgnoresClassWhitespace && Scanner.Current is ' ' or '\t')
            {
                Scanner.Position++;
            }

            var trivia = CreateClassTrivia(start, Scanner.Position);
            switch (Scanner.EmptyQuoteLength(Scanner.Position))
            {
                case 2:
                    members.Add(ParseStrayQuoteEnd(trivia));
                    break;

                case 4:
                    members.Add(ParseQuotedLiteral(trivia));
                    break;

                default:
                    return trivia;
            }
        }
    }

    /// <summary>
    /// Reports <c>[:alpha:]</c> written without the brackets around it, which PCRE rejects rather than reading as a
    /// class of five characters.
    /// </summary>
    private void ReportPosixSyntaxOutsideClass(int openBracket)
    {
        if (Scanner.Current is not (':' or '.' or '='))
            return;

        if (FindPcrePosixTerminator(openBracket, Scanner.Current) is var terminator && terminator >= 0)
        {
            AddDiagnostic(
                TextSpan.FromBounds(openBracket, terminator + 2),
                RegexDiagnosticIds.InvalidPosixBracketExpression,
                Scanner.Current == ':' ? "A POSIX named class is only allowed inside a character class." : "POSIX collating elements are not supported.");
        }
    }

    /// <summary>The last code point of <paramref name="value"/>, or 0 when it is empty.</summary>
    private static int LastCodePoint(string value) => value switch
    {
        [] => 0,
        [.., var high, var low] when char.IsSurrogatePair(high, low) => char.ConvertToUtf32(high, low),
        _ => value[^1],
    };
}
