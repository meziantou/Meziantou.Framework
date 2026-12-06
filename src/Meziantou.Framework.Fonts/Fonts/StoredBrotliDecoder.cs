namespace Meziantou.Framework.Fonts;

/// <summary>
/// Expands a Brotli stream (RFC 7932) whose meta-blocks are all stored uncompressed, without the Brotli decoder of the
/// runtime, which the browser (WebAssembly) does not have.
/// </summary>
/// <remarks>
/// <para>
/// Such a stream is its data in blocks, each behind a header of a few bits, then an empty last meta-block. The fonts the
/// libraries bundle are WOFF2 files whose stream is written that way (<c>tools/Meziantou.Framework.Fonts.UncompressedWoff2</c>),
/// so that they load on every platform; the build compresses them with Deflate.
/// </para>
/// <para>
/// Any other stream is left to <see cref="System.IO.Compression.BrotliDecoder"/>: a compressed or a metadata
/// meta-block, a reserved window size, padding bits that are not zero, a stream that is truncated or that does not
/// expand to exactly the length of the destination.
/// </para>
/// </remarks>
internal static class StoredBrotliDecoder
{
    /// <summary>Expands the stream when it only has uncompressed meta-blocks and expands to exactly <paramref name="destination"/>.</summary>
    /// <returns><see langword="true"/> when the stream was expanded; <see langword="false"/> when another decoder must read it.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var reader = new BitReader(source);

        // Section 9.1: the window size, which an uncompressed meta-block does not use. 3 bits 0 then 001 is reserved
        // (the large window of a later extension).
        if (!reader.TryRead(1, out var windowFlag))
            return false;

        if (windowFlag != 0)
        {
            if (!reader.TryRead(3, out var windowBits))
                return false;

            if (windowBits == 0 && (!reader.TryRead(3, out var smallWindowBits) || smallWindowBits == 1))
                return false;
        }

        // Section 9.2: the meta-block headers
        var written = 0;
        while (true)
        {
            if (!reader.TryRead(1, out var isLast))
                return false;

            if (isLast != 0)
            {
                // ISLASTEMPTY: a last meta-block that has data is compressed
                return reader.TryRead(1, out var isLastEmpty) && isLastEmpty != 0 && reader.TrySkipToByteBoundary() && written == destination.Length;
            }

            // MNIBBLES: 3 is a metadata meta-block
            if (!reader.TryRead(2, out var nibbleCode) || nibbleCode == 3)
                return false;

            var nibbles = (int)nibbleCode + 4;
            if (!reader.TryRead(nibbles * 4, out var lengthMinusOne))
                return false;

            // A length of more than 4 nibbles has a last nibble that is not 0
            if (nibbles > 4 && lengthMinusOne >> ((nibbles - 1) * 4) == 0)
                return false;

            if (!reader.TryRead(1, out var isUncompressed) || isUncompressed == 0 || !reader.TrySkipToByteBoundary())
                return false;

            var length = (int)lengthMinusOne + 1;
            if (length > destination.Length - written || !reader.TryReadBytes(length, out var block))
                return false;

            block.CopyTo(destination[written..]);
            written += length;
        }
    }

    /// <summary>Reads the bits of a Brotli stream, from the least significant bit of each byte.</summary>
    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private long _bitPosition;

        public bool TryRead(int count, out uint value)
        {
            value = 0;
            if (_bitPosition + count > (long)_data.Length * 8)
                return false;

            for (var i = 0; i < count; i++)
            {
                var bit = (_data[(int)(_bitPosition >> 3)] >> (int)(_bitPosition & 7)) & 1;
                value |= (uint)bit << i;
                _bitPosition++;
            }

            return true;
        }

        /// <summary>Skips the bits to the next byte boundary, which must be 0.</summary>
        public bool TrySkipToByteBoundary()
        {
            var padding = (int)((8 - (_bitPosition & 7)) & 7);
            return TryRead(padding, out var value) && value == 0;
        }

        /// <summary>Reads bytes, at a byte boundary.</summary>
        public bool TryReadBytes(int count, out ReadOnlySpan<byte> bytes)
        {
            var offset = _bitPosition >> 3;
            if (count > _data.Length - offset)
            {
                bytes = default;
                return false;
            }

            bytes = _data.Slice((int)offset, count);
            _bitPosition += (long)count * 8;
            return true;
        }
    }
}
