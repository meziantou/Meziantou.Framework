namespace Meziantou.Framework.Imaging.CorpusGenerator.Common;

/// <summary>
/// Writes a Brotli stream (RFC 7932) whose meta-blocks are stored uncompressed: the data, in blocks of 64 KiB at most,
/// each behind a header of three bytes, then an empty last meta-block.
/// </summary>
/// <remarks>
/// Any Brotli decoder reads such a stream; the fonts library expands it without a Brotli decoder, which the browser
/// (WebAssembly) does not have. The stream is a little longer than its data: it is for data that is compressed by other
/// means, such as an embedded resource the build compresses with Deflate.
/// </remarks>
internal static class FontStoredBrotli
{
    private const int MaxBlockLength = 1 << 16;

    /// <summary>Writes the data in a Brotli stream of uncompressed meta-blocks.</summary>
    public static byte[] Write(ReadOnlySpan<byte> data)
    {
        var blockCount = (data.Length + MaxBlockLength - 1) / MaxBlockLength;
        var output = new byte[data.Length + (3 * blockCount) + 1];
        var position = 0;
        var isFirst = true;
        for (var offset = 0; offset < data.Length; offset += MaxBlockLength)
        {
            var length = Math.Min(MaxBlockLength, data.Length - offset);

            // Section 9.1: WBITS = 16 is the single bit 0, before the first meta-block only. Section 9.2: ISLAST = 0,
            // MNIBBLES = 4 (the 2 bits 0), MLEN - 1 in 16 bits, ISUNCOMPRESSED = 1, then zeros to the byte boundary.
            var shift = isFirst ? 1 : 0;
            var header = ((uint)(length - 1) << (3 + shift)) | (1u << (19 + shift));
            output[position++] = (byte)header;
            output[position++] = (byte)(header >> 8);
            output[position++] = (byte)(header >> 16);
            data.Slice(offset, length).CopyTo(output.AsSpan(position));
            position += length;
            isFirst = false;
        }

        // ISLAST = 1 and ISLASTEMPTY = 1; a stream without data also starts with WBITS
        output[position++] = isFirst ? (byte)0b110 : (byte)0b11;
        return output[..position];
    }
}
