using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of <see cref="HtmlFormatter.WriteEscaped"/>, which tests the characters while it copies them by blocks to the buffer of
/// the serializers: the output is compared with characters escaped one by one, and with the output of another text writer.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int HtmlEscapeMaxLength = 2048;

    private static string[] HtmlEscapeTokens => ["&", "<", ">", "\"", "\u00A0", "&&", "<>", "aaaaaaa", "aaaaaaaa", "\u0126", "\uA000"];

    [FuzzTarget("webplatform-html-escape", MaxLength = HtmlEscapeMaxLength)]
    [FuzzSeedSource(nameof(GetHtmlEscapeSeeds))]
    [FuzzDictionary(nameof(HtmlEscapeTokens))]
    public static void HtmlEscape(string input)
    {
        CheckHtmlEscape(input, attributeMode: false);
        CheckHtmlEscape(input, attributeMode: true);
    }

    private static void CheckHtmlEscape(string input, bool attributeMode)
    {
        var expected = new StringBuilder("[");
        foreach (var c in input)
        {
            _ = c switch
            {
                '&' => expected.Append("&amp;"),
                '<' => expected.Append("&lt;"),
                '>' => expected.Append("&gt;"),
                '"' when attributeMode => expected.Append("&quot;"),
                '\u00A0' => expected.Append("&nbsp;"),
                _ => expected.Append(c),
            };
        }

        expected.Append(']');
        var pooledWriter = new PooledStringWriter();
        try
        {
            CheckHtmlEscape(pooledWriter, input, attributeMode, expected.ToString());
        }
        finally
        {
            pooledWriter.Release();
            pooledWriter.Dispose();
        }

        using var stringWriter = new StringWriter(CultureInfo.InvariantCulture);
        CheckHtmlEscape(stringWriter, input, attributeMode, expected.ToString());
    }

    private static void CheckHtmlEscape(TextWriter writer, string input, bool attributeMode, string expected)
    {
        writer.Write('[');
        HtmlFormatter.WriteEscaped(writer, input, attributeMode);
        writer.Write(']');
        FuzzAssert.Equal(expected, writer.ToString(), $"{FuzzAssert.Format(input)} is not escaped as expected by {writer.GetType().Name} (attribute mode: {attributeMode})");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHtmlEscapeSeeds()
    {
        string[] values =
        [
            "",
            "a < b & \"c\"",
            "1 < 2 && 3 > 2\u00A0!",
            "Lorem ipsum dolor sit amet, consectetur adipiscing elit.",
            new string('a', 100) + "&" + new string('b', 100) + "<",
            new string('"', 300),
            new string('\u00A0', 300),
            "\u0126\u013C\u013E\u0122\u01A0\uA000 \u65E5\u672C\u8A9E & \U0001F600",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("html-escape-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
