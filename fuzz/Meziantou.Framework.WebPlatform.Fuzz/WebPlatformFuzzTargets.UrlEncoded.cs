using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Encodings;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The percent-decoding, the application/x-www-form-urlencoded parser and URLSearchParams, and the ordered set parser
public static partial class WebPlatformFuzzTargets
{
    private const int UrlEncodedMaxLength = 4096;

    /// <summary>The tokens of the application/x-www-form-urlencoded target.</summary>
    private static string[] UrlEncodedTokens => ["&", "=", "+", "%", "%2B", "%25", "%26", "%3D", "%00", "%EF%BB%BF", "%C3%A9", "%C3", "%F0%9F%98%80", "%zz", "%2", "a=1&b=1&", "é", "\uFEFF"];

    private static IEnumerable<(string Name, byte[] Data)> GetUrlEncodedSeeds()
    {
        string[] inputs = ["", "a=1&b=2", "a=1&b=1&a=2&b=2&a=3", "a=%20b&c=d~", "a+b=c+d%2B", "%", "%%", "%4", "%zz%41", "=%EF%BB%BFx", "a=%C3&b=%E9", "&&=&a", "a=" + new string('x', 300) + "%41+"];
        return inputs.Select((input, index) => ($"seed-{index}", Encoding.UTF8.GetBytes(input)));
    }

    /// <summary>
    /// Compares the percent-decoding, the application/x-www-form-urlencoded parser and the methods of URLSearchParams with
    /// direct implementations of the specification.
    /// </summary>
    [FuzzTarget("webplatform-urlencoded")]
    [FuzzSeedSource(nameof(GetUrlEncodedSeeds))]
    [FuzzDictionary(nameof(UrlEncodedTokens))]
    public static void UrlEncoded(ReadOnlySpan<byte> data)
    {
        var bytes = data[..Math.Min(data.Length, UrlEncodedMaxLength)].ToArray();
        var expected = ReferencePercentDecode(bytes);
        FuzzAssert.Equal(Convert.ToHexString(expected), Convert.ToHexString(PercentEncoding.PercentDecode(bytes)), "The percent-decoded bytes differ");

        var inPlace = bytes.ToArray();
        FuzzAssert.Equal(Convert.ToHexString(expected), Convert.ToHexString(inPlace, 0, PercentEncoding.PercentDecode(inPlace, inPlace)), "The bytes percent-decoded in place differ");

        var text = FuzzText.Decode(bytes);
        FuzzAssert.Equal(Convert.ToHexString(ReferencePercentDecode(Encoding.UTF8.GetBytes(text))), Convert.ToHexString(PercentEncoding.PercentDecode(text)), "The percent-decoded string differs");

        var entries = FormUrlEncoded.Parse(bytes);
        FuzzAssert.Equal(FormatEntries(ReferenceParseUrlEncoded(bytes)), FormatEntries(entries), "The entries differ");

        // set() keeps the first pair of the name, and delete() removes all of them
        foreach (var name in entries.Select(entry => entry.Key).Distinct(StringComparer.Ordinal).Take(8))
        {
            var searchParams = new UrlSearchParams(FormUrlEncoded.Serialize(entries));
            searchParams.Set(name, "v");
            var expectedEntries = new List<KeyValuePair<string, string>>();
            var found = false;
            foreach (var entry in entries)
            {
                if (entry.Key != name)
                {
                    expectedEntries.Add(entry);
                }
                else if (!found)
                {
                    found = true;
                    expectedEntries.Add(new(name, "v"));
                }
            }

            FuzzAssert.Equal(FormatEntries(expectedEntries), FormatEntries([.. searchParams]), "The pairs differ after set()");

            searchParams.Delete(name);
            expectedEntries.RemoveAll(entry => entry.Key == name);
            FuzzAssert.Equal(FormatEntries(expectedEntries), FormatEntries([.. searchParams]), "The pairs differ after delete()");
        }
    }

    /// <summary>The tokens of the ordered set target.</summary>
    private static string[] OrderedSetTokens => [" ", "\t", "\n", "\f", "\r", "\u00A0", "a b c d e f g h i j k l m n o p q r s t ", "a", "A"];

    private static IEnumerable<(string Name, byte[] Data)> GetOrderedSetSeeds()
    {
        string[] inputs = ["", "  ", "a b a", "a\tb\nc\fd\re", "a A a\u00A0b", "a b c d e f g h i j k l m n o p q r s t a q t u u"];
        return inputs.Select((input, index) => ($"seed-{index}", Encoding.UTF8.GetBytes(input)));
    }

    /// <summary>Compares the ordered set parser with a linear implementation of the specification.</summary>
    [FuzzTarget("webplatform-ordered-set")]
    [FuzzSeedSource(nameof(GetOrderedSetSeeds))]
    [FuzzDictionary(nameof(OrderedSetTokens))]
    public static void OrderedSet(ReadOnlySpan<byte> data)
    {
        var text = FuzzText.Decode(data[..Math.Min(data.Length, UrlEncodedMaxLength)]);
        var expected = new List<string>();
        foreach (var token in text.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!expected.Contains(token))
            {
                expected.Add(token);
            }
        }

        FuzzAssert.Equal(FuzzAssert.Format(string.Join(' ', expected)), FuzzAssert.Format(string.Join(' ', OrderedSets.Parse(text))), "The tokens differ");
    }

    /// <summary>https://url.spec.whatwg.org/#percent-decode</summary>
    private static byte[] ReferencePercentDecode(ReadOnlySpan<byte> input)
    {
        var output = new List<byte>(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            if (input[i] == '%' && i + 2 < input.Length && char.IsAsciiHexDigit((char)input[i + 1]) && char.IsAsciiHexDigit((char)input[i + 2]))
            {
                output.Add(Convert.ToByte(Encoding.ASCII.GetString(input.Slice(i + 1, 2)), fromBase: 16));
                i += 2;
            }
            else
            {
                output.Add(input[i]);
            }
        }

        return [.. output];
    }

    /// <summary>https://url.spec.whatwg.org/#concept-urlencoded-parser, with the decoder of the Encoding Standard</summary>
    private static List<KeyValuePair<string, string>> ReferenceParseUrlEncoded(ReadOnlySpan<byte> input)
    {
        var output = new List<KeyValuePair<string, string>>();
        foreach (var range in input.Split((byte)'&'))
        {
            var sequence = input[range];
            if (sequence.IsEmpty)
                continue;

            var equals = sequence.IndexOf((byte)'=');
            output.Add(equals < 0 ? new(Decode(sequence), "") : new(Decode(sequence[..equals]), Decode(sequence[(equals + 1)..])));
        }

        return output;

        static string Decode(ReadOnlySpan<byte> value)
        {
            var copy = value.ToArray();
            copy.AsSpan().Replace((byte)'+', (byte)' ');
            return WebEncodingRegistry.CreateDecoder(WebEncodingId.Utf8).DecodeToString(ReferencePercentDecode(copy));
        }
    }
}
