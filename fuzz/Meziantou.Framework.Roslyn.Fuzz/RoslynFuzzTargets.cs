using System.Globalization;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Roslyn.Fuzz;

/// <summary>
/// <see cref="CSharpVirtualCharService.TryConvertToVirtualChars"/> converts every literal without errors, outside the
/// preprocessor directives and the tokens that the parser skipped, to the characters of its value, whose spans are ordered, in the token, and made of the
/// source character itself, an escape sequence, or a doubled quote or brace.
/// </summary>
public static partial class RoslynFuzzTargets
{
    private static readonly CSharpParseOptions ParseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    private static readonly string[] Tokens =
    [
        "\"", "@\"", "$\"", "$@\"", "@$\"", "\"\"\"", "\"\"\"\"", "$\"\"\"", "$$\"\"\"", "u8", "U8", "'",
        "\\u", "\\U", "\\x", "\\t", "\\\\", "\\\"", "\\'", "\\0", "\\e", "\\uD83D", "\\U0001F600", "\\U0010FFFF",
        "{", "}", "{{", "}}", "{x}", "{x:X2}", "{x,5}", "{{x}}", "\n", "\r\n", "    ", "\t",
        "#line ", "#pragma checksum ", "#if ", "#endif", "/*", "*/", "//", "😀", "\u200B",
    ];

    /// <summary>
    /// The input is a mode byte, then C# code: an expression in a method when the low bit of the mode is 0, else a
    /// compilation unit.
    /// </summary>
    [FuzzTarget("roslyn-virtual-chars")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void VirtualChars(byte mode, string code)
    {
        var source = (mode & 1) is 0 ? "class C { void M(int x, int a) { _ = " + code + "; } }" : code;
        var syntaxTree = CSharpSyntaxTree.ParseText(source, ParseOptions);
        var text = syntaxTree.GetText();
        foreach (var token in syntaxTree.GetRoot().DescendantTokens(descendIntoTrivia: true))
        {
            var chars = CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token);
            if (chars.IsDefault)
            {
                FuzzAssert.False(MustBeConverted(token), $"The literal {FuzzAssert.Format(token.Text)} is converted");
                continue;
            }

            FuzzAssert.Equal(GetExpectedValue(token), chars.CreateString(), "The value of the literal " + FuzzAssert.Format(token.Text));

            var isMultiLineRawString = IsMultiLineRawString(token);
            var previousEnd = -1;
            for (var i = 0; i < chars.Length; i++)
            {
                var ch = chars[i];
                FuzzAssert.True(token.Span.Contains(ch.Span), $"The span {ch.Span} of the character {i} is in the token {token.Span}");
                if (previousEnd >= 0)
                {
                    FuzzAssert.True(isMultiLineRawString ? previousEnd <= ch.Span.Start : previousEnd == ch.Span.Start, $"The span {ch.Span} of the character {i} follows the previous one, which ends at {previousEnd}");
                }

                if (ch.Span.Length is 1)
                {
                    FuzzAssert.True(text[ch.Span.Start] == ch.Value, $"The character {i} is the source character at {ch.Span.Start}");
                }
                else
                {
                    // An escape sequence, the last 4 digits of a \U escape sequence (the low surrogate), or a doubled quote or brace
                    var first = text[ch.Span.Start];
                    var isLowSurrogateOfEscape = i > 0 && char.IsLowSurrogate(ch.Value) && ch.Span.Length is 4 && chars[i - 1].Span.End == ch.Span.Start && text[chars[i - 1].Span.Start + 1] is 'U';
                    FuzzAssert.True(first is '\\' || isLowSurrogateOfEscape || (ch.Span.Length is 2 && first == ch.Value && text[ch.Span.Start + 1] == ch.Value), $"The span {ch.Span} of the character {i} is an escape sequence");
                }

                FuzzAssert.True(chars.Find(ch.Span.Start) == ch, $"Find({ch.Span.Start}) returns the character {i}");
                previousEnd = ch.Span.End;
            }
        }
    }

    /// <summary>Gets a value indicating whether the token is a literal that the service supports in all the cases.</summary>
    private static bool MustBeConverted(SyntaxToken token)
    {
        // The directives and the tokens that the parser skipped are structured trivia
        if (token.ContainsDiagnostics || token.Parent?.FirstAncestorOrSelf<StructuredTriviaSyntax>(ascendOutOfTrivia: true) is not null)
            return false;

        return token.Kind() is SyntaxKind.StringLiteralToken or SyntaxKind.CharacterLiteralToken or SyntaxKind.Utf8StringLiteralToken
            or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.Utf8SingleLineRawStringLiteralToken;
    }

    private static string GetExpectedValue(SyntaxToken token)
    {
        // The value text of the interpolated strings that are not raw strings keeps the braces escaped
        var value = token.ValueText;
        if (token.IsKind(SyntaxKind.InterpolatedStringTextToken) && GetInterpolatedString(token) is { } interpolatedString
            && interpolatedString.StringStartToken.Kind() is SyntaxKind.InterpolatedStringStartToken or SyntaxKind.InterpolatedVerbatimStringStartToken)
        {
            value = value.Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal);
        }

        return value;
    }

    private static bool IsMultiLineRawString(SyntaxToken token)
    {
        if (token.Kind() is SyntaxKind.MultiLineRawStringLiteralToken or SyntaxKind.Utf8MultiLineRawStringLiteralToken)
            return true;

        return token.Parent is InterpolatedStringTextSyntax && GetInterpolatedString(token)?.StringStartToken.IsKind(SyntaxKind.InterpolatedMultiLineRawStringStartToken) is true;
    }

    private static InterpolatedStringExpressionSyntax? GetInterpolatedString(SyntaxToken token)
    {
        var parent = token.Parent;
        if (parent is InterpolationFormatClauseSyntax)
        {
            parent = parent.Parent;
        }

        return parent?.Parent as InterpolatedStringExpressionSyntax;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        var index = 0;
        foreach (var literal in GetLiterals())
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"literal-{index}"), [0], literal);
            index++;
        }

        yield return FuzzSeed.FromText("directives", [1], """
            #line 1 "a\b.cs"
            #pragma checksum "file.cs" "{ff1816ec-aa5e-4d10-87f7-6f4963833460}" "ab007f1d23d9"
            class C { string F = "a\tb"; }
            """);
        yield return FuzzSeed.FromText("invalid-escape", [0], """ "\q" """);
        yield return FuzzSeed.FromText("escape-character", [0], """ "a\eb" """);
    }

    /// <summary>Gets the literals that the unit tests convert.</summary>
    private static string[] GetLiterals()
    {
        var source = FuzzResources.ReadText(typeof(RoslynFuzzTargets).Assembly, "RoslynHelperTests.cs").ReplaceLineEndings("\n");
        var match = LiteralsRegex().Match(source);
        FuzzAssert.True(match.Success, "The unit tests declare the literals");

        // The content of the raw string literal, without its indentation
        var indentation = match.Groups["indentation"].Value;
        var lines = match.Groups["content"].Value.Split('\n').Select(line => line.StartsWith(indentation, StringComparison.Ordinal) ? line[indentation.Length..] : line);
        return string.Join('\n', lines).Split("\n====\n");
    }

    [GeneratedRegex("VirtualCharLiterals = \"\"\"\"\"\n(?<content>.*?)\n(?<indentation>[ ]*)\"\"\"\"\";", RegexOptions.ExplicitCapture | RegexOptions.Singleline, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex LiteralsRegex();
}
