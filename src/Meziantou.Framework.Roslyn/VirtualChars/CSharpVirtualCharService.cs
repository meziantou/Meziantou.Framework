#if !MEZIANTOU_FRAMEWORK_ROSLYN_ENABLE_WARNINGS
#pragma warning disable
#endif
#nullable enable
using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.Roslyn;

// Based on https://github.com/dotnet/roslyn/blob/542d71d29d5417c9bd8910eebed4f9ff6acdd402/src/Workspaces/SharedUtilitiesAndExtensions/Compiler/CSharp/EmbeddedLanguages/VirtualChars/CSharpVirtualCharService.cs (MIT license)

/// <summary>
/// Converts the C# string and character literal tokens to the characters of their value, each with the span of the source
/// text that produces it, so a diagnostic can be reported on the characters of a literal even when they are written with
/// escape sequences.
/// </summary>
/// <remarks>
/// For example, the token <c>"G\u006fo"</c> at position 0 is converted to <c>'G'</c> at <c>[1..2)</c>, <c>'o'</c> at
/// <c>[2..8)</c> and <c>'o'</c> at <c>[8..9)</c>.
/// </remarks>
#if !MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE
[Microsoft.CodeAnalysis.Embedded]
#endif
internal sealed class CSharpVirtualCharService
{
    private CSharpVirtualCharService()
    {
    }

    /// <summary>Gets the instance of the service.</summary>
    public static CSharpVirtualCharService Instance { get; } = new();

    /// <summary>
    /// Converts a literal token to the characters of its value.
    /// </summary>
    /// <param name="token">
    /// A string literal (regular, verbatim, raw or UTF-8), a character literal, or the text of an interpolated string
    /// (<see cref="SyntaxKind.InterpolatedStringTextToken"/>).
    /// </param>
    /// <returns>
    /// One <see cref="VirtualChar"/> for each UTF-16 code unit of the value of the literal, ordered by their spans, which
    /// do not include the delimiters of the literal. Except in the multi-line raw string literals, whose indentation is
    /// not part of the value, the spans are contiguous. The value is <see cref="SyntaxToken.ValueText"/>, except in the
    /// text of the interpolated strings that are not raw strings, where <c>{{</c> and <c>}}</c> are one brace of the value.
    /// Returns the <see langword="default"/> value (see <see cref="VirtualCharSequence.IsDefault"/>) when the token is
    /// not a literal, has errors, is in a preprocessor directive such as <c>#line</c>, which does not support escape
    /// sequences, or was skipped by the parser.
    /// </returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Called on Instance, as in Roslyn")]
    public VirtualCharSequence TryConvertToVirtualChars(SyntaxToken token)
    {
        // The escape sequences of a literal without diagnostics are well-formed
        if (token.ContainsDiagnostics)
            return default;

        // The literals of the preprocessor directives (#line, #pragma checksum) have no escape sequences, and the tokens
        // that the parser skipped can be malformed even without diagnostics: the diagnostics are on the trivia
        if (token.Parent?.FirstAncestorOrSelf<StructuredTriviaSyntax>(ascendOutOfTrivia: true) is not null)
            return default;

        switch (token.Kind())
        {
            case SyntaxKind.CharacterLiteralToken:
                return TryConvertStringToVirtualChars(token, "'", "'", escapeBraces: false);

            case SyntaxKind.StringLiteralToken:
                return token.IsVerbatimStringLiteral()
                    ? TryConvertVerbatimStringToVirtualChars(token, "@\"", "\"", escapeBraces: false)
                    : TryConvertStringToVirtualChars(token, "\"", "\"", escapeBraces: false);

            case SyntaxKind.Utf8StringLiteralToken:
                return token.IsVerbatimStringLiteral()
                    ? TryConvertVerbatimStringToVirtualChars(token, "@\"", "\"u8", escapeBraces: false)
                    : TryConvertStringToVirtualChars(token, "\"", "\"u8", escapeBraces: false);

            case SyntaxKind.SingleLineRawStringLiteralToken:
            case SyntaxKind.Utf8SingleLineRawStringLiteralToken:
                return TryConvertSingleLineRawStringToVirtualChars(token);

            case SyntaxKind.MultiLineRawStringLiteralToken:
            case SyntaxKind.Utf8MultiLineRawStringLiteralToken:
                return token.Parent is LiteralExpressionSyntax literalExpression
                    ? TryConvertMultiLineRawStringToVirtualChars(token, literalExpression, tokenIncludeDelimiters: true)
                    : default;

            case SyntaxKind.InterpolatedStringTextToken:
                {
                    var parent = token.Parent;
                    var isFormatClause = parent is InterpolationFormatClauseSyntax;
                    if (isFormatClause)
                    {
                        // The format clause is in an interpolation, which is in the interpolated string
                        parent = parent?.Parent;
                    }

                    if (parent?.Parent is not InterpolatedStringExpressionSyntax interpolatedString)
                        return default;

                    return interpolatedString.StringStartToken.Kind() switch
                    {
                        SyntaxKind.InterpolatedStringStartToken => TryConvertStringToVirtualChars(token, "", "", escapeBraces: true),
                        SyntaxKind.InterpolatedVerbatimStringStartToken => TryConvertVerbatimStringToVirtualChars(token, "", "", escapeBraces: true),
                        SyntaxKind.InterpolatedSingleLineRawStringStartToken => TryConvertSingleLineRawStringToVirtualChars(token),

                        // The format clauses are single-line, even in a multi-line raw string
                        SyntaxKind.InterpolatedMultiLineRawStringStartToken => isFormatClause
                            ? TryConvertSingleLineRawStringToVirtualChars(token)
                            : TryConvertMultiLineRawStringToVirtualChars(token, interpolatedString, tokenIncludeDelimiters: false),
                        _ => default,
                    };
                }

            default:
                return default;
        }
    }

    /// <summary>
    /// Gets the character to write after a backslash to escape a character in a regular C# string literal.
    /// For example, the tab character is escaped as <c>\t</c>, so this method returns <c>t</c>.
    /// </summary>
    /// <param name="ch">The character to escape.</param>
    /// <param name="escapedChar">The character to write after the backslash.</param>
    /// <returns><see langword="true"/> if the character has a single-character escape sequence; otherwise, <see langword="false"/>.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Called on Instance, as in Roslyn")]
    public bool TryGetEscapeCharacter(VirtualChar ch, out char escapedChar)
    {
        // The single quote does not need to be escaped in a string literal. '\e' is not used as it requires C# 13.
        escapedChar = ch.Value switch
        {
            '"' => '"',
            '\\' => '\\',
            '\0' => '0',
            '\a' => 'a',
            '\b' => 'b',
            '\f' => 'f',
            '\n' => 'n',
            '\r' => 'r',
            '\t' => 't',
            '\v' => 'v',
            _ => '\0',
        };

        return escapedChar is not '\0';
    }

    /// <summary>
    /// Converts the literals that escape the double quotes by doubling them: the verbatim strings, and the text of the
    /// interpolated verbatim strings, which also escape the braces by doubling them.
    /// </summary>
    private static VirtualCharSequence TryConvertVerbatimStringToVirtualChars(SyntaxToken token, string startDelimiter, string endDelimiter, bool escapeBraces)
    {
        var tokenText = token.Text;
        if (!TryGetContentBounds(tokenText, startDelimiter, endDelimiter, out var startIndexInclusive, out var endIndexExclusive))
            return default;

        // Without escape sequences, each character maps to a single character of the source: the sequence uses the text of the token
        var offset = token.SpanStart;
        if (!ContainsEscape(tokenText, startIndexInclusive, endIndexExclusive, '"', escapeBraces))
            return CreateTextSequence(tokenText, offset, startIndexInclusive, endIndexExclusive);

        var result = ImmutableArray.CreateBuilder<VirtualChar>(endIndexExclusive - startIndexInclusive);
        for (var index = startIndexInclusive; index < endIndexExclusive;)
        {
            var ch = tokenText[index];
            if (ch is '"' || (escapeBraces && IsOpenOrCloseBrace(ch)))
            {
                if (index + 1 >= endIndexExclusive || tokenText[index + 1] != ch)
                    return default;

                result.Add(new VirtualChar(ch, new TextSpan(offset + index, 2)));
                index += 2;
            }
            else
            {
                result.Add(new VirtualChar(ch, new TextSpan(offset + index, 1)));
                index++;
            }
        }

        return VirtualCharSequence.Create(result.ToImmutable());
    }

    private static VirtualCharSequence TryConvertSingleLineRawStringToVirtualChars(SyntaxToken token)
    {
        var tokenText = token.Text;
        var startIndexInclusive = 0;
        var endIndexExclusive = tokenText.Length;

        if (token.IsKind(SyntaxKind.Utf8SingleLineRawStringLiteralToken))
        {
            if (!tokenText.EndsWith("u8", StringComparison.OrdinalIgnoreCase))
                return default;

            endIndexExclusive -= "u8".Length;
        }

        if (token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken) || token.IsKind(SyntaxKind.Utf8SingleLineRawStringLiteralToken))
        {
            // The content is between the same number of quotes, at least 3
            while (startIndexInclusive < endIndexExclusive && tokenText[startIndexInclusive] is '"')
            {
                if (tokenText[endIndexExclusive - 1] is not '"')
                    return default;

                startIndexInclusive++;
                endIndexExclusive--;
            }

            if (startIndexInclusive < 3 || startIndexInclusive > endIndexExclusive)
                return default;
        }

        return CreateTextSequence(tokenText, token.SpanStart, startIndexInclusive, endIndexExclusive);
    }

    /// <summary>
    /// Converts the content of a multi-line raw string literal, without the indentation that is not part of its value.
    /// </summary>
    /// <param name="parentExpression">
    /// The literal or the interpolated string that contains the token. The whitespace before its closing quotes is the
    /// indentation to remove from each line.
    /// </param>
    /// <param name="tokenIncludeDelimiters">
    /// <see langword="true"/> if the token contains the delimiters: the first line (the opening quotes) and the last line
    /// (the closing quotes) of the token are not part of the value.
    /// </param>
    private static VirtualCharSequence TryConvertMultiLineRawStringToVirtualChars(SyntaxToken token, ExpressionSyntax parentExpression, bool tokenIncludeDelimiters)
    {
        foreach (var diagnostic in parentExpression.GetDiagnostics())
        {
            if (diagnostic.Severity is DiagnosticSeverity.Error)
                return default;
        }

        // The first text of the literal starts with the indentation of its first line. The next ones start after an
        // interpolation, on a line whose indentation was already removed.
        var isFirstChunk = parentExpression is LiteralExpressionSyntax
            || (parentExpression is InterpolatedStringExpressionSyntax interpolatedString && interpolatedString.Contents.Count > 0 && interpolatedString.Contents[0] == token.Parent);

        var parentSourceText = parentExpression.SyntaxTree.GetText();
        var indentationLength = GetFirstNonWhitespaceOffset(parentSourceText.Lines.GetLineFromPosition(parentExpression.Span.End)) ?? 0;

        var tokenSourceText = SourceText.From(token.Text);
        var startLineInclusive = tokenIncludeDelimiters ? 1 : 0;
        var lastLineExclusive = tokenIncludeDelimiters ? tokenSourceText.Lines.Count - 1 : tokenSourceText.Lines.Count;

        var offset = token.SpanStart;
        var result = ImmutableArray.CreateBuilder<VirtualChar>(tokenSourceText.Length);
        for (var lineNumber = startLineInclusive; lineNumber < lastLineExclusive; lineNumber++)
        {
            var currentLine = tokenSourceText.Lines[lineNumber];
            var lineSpan = currentLine.Span;
            var lineStart = lineSpan.Start;
            if (isFirstChunk || lineNumber > startLineInclusive)
            {
                lineStart = lineSpan.Length > indentationLength ? lineSpan.Start + indentationLength : lineSpan.End;
            }

            // The line break of the last line of the content is not part of the value
            var lineEnd = lineNumber == lastLineExclusive - 1 ? currentLine.End : currentLine.EndIncludingLineBreak;
            for (var i = lineStart; i < lineEnd; i++)
            {
                result.Add(new VirtualChar(tokenSourceText[i], new TextSpan(offset + i, 1)));
            }
        }

        return VirtualCharSequence.Create(result.ToImmutable());
    }

    /// <summary>
    /// Converts the literals that support the escape sequences: the regular strings, the characters, and the text of the
    /// regular interpolated strings, which also escape the braces by doubling them.
    /// </summary>
    private static VirtualCharSequence TryConvertStringToVirtualChars(SyntaxToken token, string startDelimiter, string endDelimiter, bool escapeBraces)
    {
        var tokenText = token.Text;
        if (!TryGetContentBounds(tokenText, startDelimiter, endDelimiter, out var startIndexInclusive, out var endIndexExclusive))
            return default;

        var offset = token.SpanStart;
        if (!ContainsEscape(tokenText, startIndexInclusive, endIndexExclusive, '\\', escapeBraces))
            return CreateTextSequence(tokenText, offset, startIndexInclusive, endIndexExclusive);

        var result = ImmutableArray.CreateBuilder<VirtualChar>(endIndexExclusive - startIndexInclusive);
        for (var index = startIndexInclusive; index < endIndexExclusive;)
        {
            var ch = tokenText[index];
            if (ch is '\\')
            {
                var escapeLength = TryAddEscape(result, tokenText, endIndexExclusive, offset, index);
                if (escapeLength is 0)
                    return default;

                index += escapeLength;
            }
            else if (escapeBraces && IsOpenOrCloseBrace(ch))
            {
                if (index + 1 >= endIndexExclusive || tokenText[index + 1] != ch)
                    return default;

                result.Add(new VirtualChar(ch, new TextSpan(offset + index, 2)));
                index += 2;
            }
            else
            {
                result.Add(new VirtualChar(ch, new TextSpan(offset + index, 1)));
                index++;
            }
        }

        return VirtualCharSequence.Create(result.ToImmutable());
    }

    /// <summary>
    /// Adds the characters of the escape sequence at <paramref name="index"/>.
    /// </summary>
    /// <returns>The length of the escape sequence, or 0 if it is not valid.</returns>
    private static int TryAddEscape(ImmutableArray<VirtualChar>.Builder result, string tokenText, int endIndexExclusive, int offset, int index)
    {
        // Based on Lexer.ScanEscapeSequence
        if (index + 1 >= endIndexExclusive)
            return 0;

        var ch = tokenText[index + 1];
        switch (ch)
        {
            case '\'':
            case '"':
            case '\\':
                break;
            case '0': ch = '\0'; break;
            case 'a': ch = '\a'; break;
            case 'b': ch = '\b'; break;
            case 'e': ch = '\u001b'; break;
            case 'f': ch = '\f'; break;
            case 'n': ch = '\n'; break;
            case 'r': ch = '\r'; break;
            case 't': ch = '\t'; break;
            case 'v': ch = '\v'; break;

            case 'U':
                {
                    // 8 hexadecimal digits, a character of any plane
                    if (!TryParseHex(tokenText, index + 2, 8, endIndexExclusive, out var value) || value > 0x10FFFF)
                        return 0;

                    if (value < 0x10000)
                    {
                        result.Add(new VirtualChar((char)value, new TextSpan(offset + index, 10)));
                    }
                    else
                    {
                        // The high surrogate maps to "\UXXXX", and the low surrogate to the last 4 digits
                        var highSurrogate = (char)(((value - 0x10000) / 0x400) + 0xD800);
                        var lowSurrogate = (char)(((value - 0x10000) % 0x400) + 0xDC00);
                        result.Add(new VirtualChar(highSurrogate, new TextSpan(offset + index, 6)));
                        result.Add(new VirtualChar(lowSurrogate, new TextSpan(offset + index + 6, 4)));
                    }

                    return 10;
                }

            case 'u':
                {
                    // 4 hexadecimal digits
                    if (!TryParseHex(tokenText, index + 2, 4, endIndexExclusive, out var value))
                        return 0;

                    result.Add(new VirtualChar((char)value, new TextSpan(offset + index, 6)));
                    return 6;
                }

            case 'x':
                {
                    // 1 to 4 hexadecimal digits
                    var value = 0;
                    var digitCount = 0;
                    while (digitCount < 4 && index + 2 + digitCount < endIndexExclusive && TryGetHexValue(tokenText[index + 2 + digitCount], out var digit))
                    {
                        value = (value << 4) + digit;
                        digitCount++;
                    }

                    if (digitCount is 0)
                        return 0;

                    result.Add(new VirtualChar((char)value, new TextSpan(offset + index, 2 + digitCount)));
                    return 2 + digitCount;
                }

            default:
                return 0;
        }

        result.Add(new VirtualChar(ch, new TextSpan(offset + index, 2)));
        return 2;
    }

    private static bool TryParseHex(string text, int start, int length, int endIndexExclusive, out int value)
    {
        value = 0;
        if (start + length > endIndexExclusive)
            return false;

        for (var i = start; i < start + length; i++)
        {
            if (!TryGetHexValue(text[i], out var digit))
                return false;

            value = (value << 4) + digit;
        }

        return true;
    }

    private static bool TryGetHexValue(char c, out int value)
    {
        value = c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };

        return value >= 0;
    }

    private static bool IsOpenOrCloseBrace(char ch) => ch is '{' or '}';

    private static bool TryGetContentBounds(string tokenText, string startDelimiter, string endDelimiter, out int startIndexInclusive, out int endIndexExclusive)
    {
        startIndexInclusive = startDelimiter.Length;
        endIndexExclusive = tokenText.Length - endDelimiter.Length;

        // The suffix of the UTF-8 literals is case-insensitive ("u8" or "U8")
        return endIndexExclusive >= startIndexInclusive
            && tokenText.StartsWith(startDelimiter, StringComparison.Ordinal)
            && tokenText.EndsWith(endDelimiter, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsEscape(string tokenText, int startIndexInclusive, int endIndexExclusive, char escapeChar, bool escapeBraces)
    {
        for (var i = startIndexInclusive; i < endIndexExclusive; i++)
        {
            var ch = tokenText[i];
            if (ch == escapeChar || (escapeBraces && IsOpenOrCloseBrace(ch)))
                return true;
        }

        return false;
    }

    private static VirtualCharSequence CreateTextSequence(string tokenText, int offset, int startIndexInclusive, int endIndexExclusive)
    {
        return VirtualCharSequence.Create(offset, tokenText).GetSubSequence(TextSpan.FromBounds(startIndexInclusive, endIndexExclusive));
    }

    private static int? GetFirstNonWhitespaceOffset(TextLine line)
    {
        var text = line.Text;
        if (text is not null)
        {
            for (var i = line.Start; i < line.End; i++)
            {
                // The whitespace of the C# lexer, which includes U+001A (Ctrl-Z) unlike char.IsWhiteSpace
                if (!SyntaxFacts.IsWhitespace(text[i]))
                    return i - line.Start;
            }
        }

        return null;
    }
}
