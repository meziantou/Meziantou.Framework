using Meziantou.Framework.Compression.Internals.BZip2;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

internal static class ZpaqSuffixArray
{
    /// <summary>Sorts the suffixes of data. The first item is the empty suffix, at the end of the data.</summary>
    public static int[] Create(ReadOnlySpan<byte> data)
    {
        // The symbol 0 is the end of the text
        var text = new ushort[data.Length + 1];
        for (var i = 0; i < data.Length; i++)
        {
            text[i] = (ushort)(data[i] + 1);
        }

        var result = new int[text.Length];
        SuffixArray.Sort(new SuffixArray.UInt16Text(text), result, text.Length, alphabetSize: 257);
        return result;
    }
}
