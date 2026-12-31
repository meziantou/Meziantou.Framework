using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>The memory that the decoders of a coder or of a folder allocate.</summary>
/// <param name="Dictionaries">The size of the dictionaries and of the models, which the archive chooses.</param>
/// <param name="PeakDictionaries">The memory that they use at most when it is not limited: the dictionaries of LZMA grow, in arrays of the pool.</param>
/// <param name="Buffers">The size of the buffers, which do not depend on the archive.</param>
/// <param name="GrowingDictionaryCount">The number of dictionaries that grow.</param>
/// <param name="HasUnknownDictionary">
/// Whether the size of a dictionary is not in the headers of the archive: the window of Zstandard is in its frames. It is counted
/// as a dictionary that grows from 0 bytes, and its decoder rejects a window larger than the memory that is left.
/// </param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SevenZipMemoryUsage(long Dictionaries, long PeakDictionaries, long Buffers, int GrowingDictionaryCount, bool HasUnknownDictionary = false)
{
    public static SevenZipMemoryUsage operator +(SevenZipMemoryUsage left, SevenZipMemoryUsage right)
    {
        return new(
            left.Dictionaries + right.Dictionaries,
            left.PeakDictionaries + right.PeakDictionaries,
            left.Buffers + right.Buffers,
            left.GrowingDictionaryCount + right.GrowingDictionaryCount,
            left.HasUnknownDictionary || right.HasUnknownDictionary);
    }
}
