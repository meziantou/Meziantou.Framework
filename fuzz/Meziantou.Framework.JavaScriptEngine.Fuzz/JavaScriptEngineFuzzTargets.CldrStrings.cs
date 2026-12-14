using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.JavaScriptEngine.Intl.Data;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The strings of the collation data (<see cref="CldrCodePointDeltas"/>): the decoder rejects invalid data with an
/// <see cref="InvalidDataException"/> only, and the encoding of a decoded string is the smallest one, which decodes to the
/// same string. The encoder rejects a string with a lone surrogate with an <see cref="ArgumentException"/> only, and its
/// output decodes to the string.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private static byte[][] CldrStringTokens =>
    FuzzDictionary.Binary([
        "&", "<", "<<", "<<<", "<*", "=", "\n", "'", "[before 2]", "[reorder Hani]", "\\u",
        FuzzDictionary.Bytes([0x80]), FuzzDictionary.Bytes([0xBF]), FuzzDictionary.Bytes([0xC0, 0x00]), FuzzDictionary.Bytes([0xFF, 0xFF, 0xFF, 0x7F]),
        FuzzDictionary.Bytes(CldrCodePointDeltas.Encode("\u4E00\u4E01\u4E03")), FuzzDictionary.Bytes(CldrCodePointDeltas.Encode("\U00020000")),
        FuzzDictionary.Bytes(CldrCodePointDeltas.Encode("\uD7FF")), FuzzDictionary.Bytes(CldrCodePointDeltas.Encode("\U0010FFFF")),
    ]);

    // The first byte chooses the direction: 0 decodes the data, else encodes the text (FuzzText)
    [FuzzTarget("javascript-cldr-strings")]
    [FuzzSeedSource(nameof(GetCldrStringSeeds))]
    [FuzzDictionary(nameof(CldrStringTokens))]
    internal static void CldrStrings(byte option, ReadOnlySpan<byte> data)
    {
        if (option == 0)
        {
            string decoded;
            try
            {
                decoded = CldrCodePointDeltas.Decode(data);
            }
            catch (InvalidDataException)
            {
                return;
            }

            var encoded = CldrCodePointDeltas.Encode(decoded);
            FuzzAssert.True(encoded.Length <= data.Length, $"The encoding of {FuzzAssert.Format(decoded)} ({encoded.Length} bytes) is longer than the data ({data.Length} bytes)");
            FuzzAssert.Equal(decoded, CldrCodePointDeltas.Decode(encoded), "The encoding of the decoded string decodes to another string");
            return;
        }

        var text = FuzzText.Decode(data);
        byte[] result;
        try
        {
            result = CldrCodePointDeltas.Encode(text);
        }
        catch (ArgumentException)
        {
            FuzzAssert.True(HasLoneSurrogate(text), $"{FuzzAssert.Format(text)} is rejected");
            return;
        }

        FuzzAssert.Equal(text, CldrCodePointDeltas.Decode(result), "The encoded string decodes to another string");

        static bool HasLoneSurrogate(string value)
        {
            for (var i = 0; i < value.Length; i++)
            {
                if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    i++;
                }
                else if (char.IsSurrogate(value[i]))
                {
                    return true;
                }
            }

            return false;
        }
    }

    // The tailoring rules of the unit tests of the collation
    private static IEnumerable<(string Name, byte[] Data)> GetCldrStringSeeds()
    {
        string[] texts =
        [
            "", "abc", "&[before 2]a<<\u0101<<<\u0100<<\u00E1", "&\u4E00<\u4E01<\u4E03\n&b<*\u4E09\u4E0A\u4E0B", "&N<\u00F1<<<\u00D1", "&\u0430<\u04D9",
            "\U00020000\U0002A6DF\u4E00", "'\\u0020'", "\u007F\u0080\uFFFF\U0010FFFF",
        ];
        var index = 0;
        foreach (var text in texts)
        {
            yield return ($"decode-{index}", [0, .. CldrCodePointDeltas.Encode(text)]);
            yield return FuzzSeed.FromText($"encode-{index}", [1], text);
            index++;
        }
    }
}
