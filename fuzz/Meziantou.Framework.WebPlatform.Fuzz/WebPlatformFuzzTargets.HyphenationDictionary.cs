using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Unicode;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the reader of the hyphenation dictionaries (the <c>Unicode/Hyphenation/*.hyph</c> resources): the
/// first byte of the input is the variant (the value table) to read, and the rest is the dictionary. The reader accepts the data
/// or throws an <see cref="InvalidDataException"/>; a dictionary that it accepts hyphenates any word without reading or writing
/// outside of its data, and finds the same opportunities each time, between the limits of the patterns.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private static readonly string[] HyphenationDictionaryWords = ["hyphenation", "Silbentrennung", "associate", "разделение", "हिन्दीभाषा", "abc", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"];

    /// <summary>The magic number and the version of the format, the fields of its header.</summary>
    private static byte[][] HyphenationDictionaryTokens => FuzzDictionary.Binary("\u0003\u0001", "\u0003\u0002", "\u0000\u0000", "ÿÿ", "\u0001\u0000");

    /// <summary>Reads a hyphenation dictionary, and hyphenates words with it.</summary>
    [FuzzTarget("webplatform-hyphenation-dictionary", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetHyphenationDictionarySeeds))]
    [FuzzDictionary(nameof(HyphenationDictionaryTokens))]
    public static void HyphenationDictionaryData(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        HyphenationDictionary dictionary;
        try
        {
            dictionary = HyphenationDictionary.Read("xx", new MemoryStream(data[1..].ToArray()), data[0] % 4);
        }
        catch (InvalidDataException)
        {
            return;
        }

        Span<bool> first = stackalloc bool[64];
        Span<bool> second = stackalloc bool[64];
        foreach (var word in HyphenationDictionaryWords)
        {
            var hyphenated = dictionary.Hyphenate(word, first[..word.Length]);
            FuzzAssert.Equal(hyphenated, dictionary.Hyphenate(word, second[..word.Length]), "the result of a word hyphenated again");
            FuzzAssert.True(first[..word.Length].SequenceEqual(second[..word.Length]), "the opportunities of a word hyphenated again");
            for (var i = 0; i < word.Length; i++)
            {
                FuzzAssert.True(!first[i] || (hyphenated && i >= 2 && i <= word.Length - 3), "an opportunity is 2 characters after the start of the word and 3 before its end");
            }
        }
    }

    /// <summary>The seeds: the dictionaries of the library (the small ones, and nb, whose resource has 2 variants).</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetHyphenationDictionarySeeds()
    {
        (string Resource, byte Variant)[] seeds = [("as", 0), ("hi", 0), ("eu", 0), ("pt", 0), ("la", 0), ("el", 0), ("tk", 0), ("nb", 1)];
        foreach (var (resource, variant) in seeds)
        {
            using var stream = typeof(HyphenationDictionary).Assembly.GetManifestResourceStream("Meziantou.Framework.WebPlatform.Unicode.Hyphenation." + resource + ".hyph")!;
            using var output = new MemoryStream();
            output.WriteByte(variant);
            stream.CopyTo(output);
            yield return ("hyphenation-dictionary-" + resource, output.ToArray());
        }
    }
}
