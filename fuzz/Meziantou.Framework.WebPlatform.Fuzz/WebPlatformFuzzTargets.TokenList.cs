using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of <c>DOMTokenList.add()</c> and <c>remove()</c> (https://dom.spec.whatwg.org/#interface-domtokenlist): the first line
/// of the input is the class attribute, and each next line is a call, <c>+</c> or <c>-</c> followed by its tokens, separated by
/// <c>|</c>. The list is compared with a list updated one token at a time.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int TokenListMaxLength = 1024;

    private static string[] TokenListTokens => ["+", "-", "|", "\n", " ", "a", "A", "b"];

    public static void TokenListMutations(string input)
    {
        var lines = input.Split('\n');
        var element = HtmlDocumentParser.ParseDocument("").CreateElement("p");
        element.ClassName = lines[0];
        var list = element.ClassList;
        var expected = new List<string>();
        foreach (var token in lines[0].Split([' ', '\t', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!expected.Contains(token, StringComparer.Ordinal))
            {
                expected.Add(token);
            }
        }

        FuzzAssert.True(expected.SequenceEqual(list, StringComparer.Ordinal), $"The tokens of {FuzzAssert.Format(lines[0])} are not the ones of the list");
        foreach (var line in lines.AsSpan(1))
        {
            if (line.Length == 0)
                continue;

            var isRemoval = line[0] == '-';
            var tokens = line[1..].Split('|');
            var isValid = !Array.Exists(tokens, token => token.Length == 0 || token.AsSpan().ContainsAny(" \t\f\r\n"));
            try
            {
                if (isRemoval)
                {
                    list.Remove(tokens);
                }
                else
                {
                    list.Add(tokens);
                }

                FuzzAssert.True(isValid, $"The invalid tokens of {FuzzAssert.Format(line)} are accepted");
            }
            catch (DomException)
            {
                FuzzAssert.False(isValid, $"The tokens of {FuzzAssert.Format(line)} are rejected");
                continue;
            }

            foreach (var token in tokens)
            {
                if (isRemoval)
                {
                    expected.Remove(token);
                }
                else if (!expected.Contains(token, StringComparer.Ordinal))
                {
                    expected.Add(token);
                }
            }

            FuzzAssert.True(expected.SequenceEqual(list, StringComparer.Ordinal), $"The list is not the expected one after {FuzzAssert.Format(line)}");
            FuzzAssert.Equal(string.Join(' ', expected), element.ClassName, $"The attribute is not the serialized list after {FuzzAssert.Format(line)}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTokenListSeeds()
    {
        string[] values = ["a b\n+c|d\n-a", "\n+a|b|c|d|e|f|g|h|i|j|a", "a b c d e f g h i j\n-a|b|c|d|e|f|g|h|i|z", "a a A\n+a|A|a\n-A|A", "a\n+\n+b|\n-a b\n-a", "\n-a\n+a\n-a\n+a"];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("token-list-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
