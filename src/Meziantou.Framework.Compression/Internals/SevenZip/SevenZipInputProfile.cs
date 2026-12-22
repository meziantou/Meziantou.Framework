using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// The largest number of bytes a synchronous read of a decoder can take from each of its inputs, so that
/// <see cref="SevenZipPrefetchingDecoderStream"/> can read them asynchronously before.
/// </summary>
/// <param name="MinimumInput">The number of bytes to buffer before a read.</param>
/// <param name="MaxOutput">The largest number of bytes to decode by read.</param>
/// <param name="InputPerOutputByte">The largest number of bytes that decoding a byte takes, or 0 when <paramref name="MinimumInput"/> bytes are enough for a whole read.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SevenZipInputProfile(int MinimumInput, int MaxOutput = int.MaxValue, int InputPerOutputByte = 0)
{
    /// <summary>The bytes that a read takes in addition to the ones of each byte it decodes, such as the start of a range coder.</summary>
    public const int FixedInput = 16;
}
