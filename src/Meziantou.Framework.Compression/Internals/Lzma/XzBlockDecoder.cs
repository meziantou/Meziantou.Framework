namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Decodes an XZ block after its header. The caller reads <see cref="Data"/> to its end and gives the bytes to
/// <see cref="Append"/>, then calls <see cref="ReadTrailer"/> once <see cref="TrailerSize"/> bytes of the input are buffered.
/// </summary>
internal sealed class XzBlockDecoder : IDisposable
{
    private readonly XzBlockHeader _header;
    private readonly LzmaInputBuffer _input;
    private readonly XzFormat.Check _check;
    private readonly Lzma2DecoderStream _lzma2;
    private readonly long _start;

    /// <param name="header">The header of the block.</param>
    /// <param name="input">The input, at the position that follows the header.</param>
    /// <param name="check">The check of the data, in its initial state.</param>
    /// <param name="maxMemoryUsage">The number of bytes the decoder may allocate for its window.</param>
    public XzBlockDecoder(XzBlockHeader header, LzmaInputBuffer input, XzFormat.Check check, long maxMemoryUsage)
    {
        _header = header;
        _input = input;
        _check = check;
        _start = input.TotalConsumed;
        Data = header.CreateDecoder(input, maxMemoryUsage, out _lzma2);
    }

    /// <summary>Gets the decompressed data.</summary>
    public Stream Data { get; }

    /// <summary>Gets the number of decompressed bytes.</summary>
    public long UncompressedSize { get; private set; }

    /// <summary>Gets the size of the block without its padding, which the index stores. It is known after <see cref="ReadTrailer"/>.</summary>
    public long UnpaddedSize { get; private set; }

    /// <summary>Gets the size of the padding and of the check, once all the data was read.</summary>
    public int TrailerSize => GetPadding(_input.TotalConsumed - _start) + _check.Size;

    /// <summary>Gets the size of the padding of a block, from the size of its compressed data.</summary>
    public static int GetPadding(long compressedSize) => (int)(-compressedSize & 3);

    /// <summary>Adds bytes of <see cref="Data"/> to the check.</summary>
    public void Append(ReadOnlySpan<byte> data)
    {
        UncompressedSize += data.Length;
        if (_header.UncompressedSize >= 0 && UncompressedSize > _header.UncompressedSize)
            throw new InvalidDataException("The XZ data is corrupt: a block is longer than its declared uncompressed size.");

        _check.Append(data);
    }

    /// <summary>Verifies the sizes of the block, its padding, and its check.</summary>
    public void ReadTrailer()
    {
        if (!_lzma2.IsFinished)
            throw new InvalidDataException("The XZ data is corrupt: a block ends before the end of its LZMA2 data.");

        var compressedSize = _input.TotalConsumed - _start;
        if (_header.CompressedSize >= 0 && compressedSize != _header.CompressedSize)
            throw new InvalidDataException("The XZ data is corrupt: the compressed size of a block does not match its header.");

        if (_header.UncompressedSize >= 0 && UncompressedSize != _header.UncompressedSize)
            throw new InvalidDataException("The XZ data is corrupt: the uncompressed size of a block does not match its header.");

        if (_input.ReadExactly(GetPadding(compressedSize)).ContainsAnyExcept((byte)0))
            throw new InvalidDataException("The XZ data is corrupt: the padding of a block is not zero.");

        var expected = _input.ReadExactly(_check.Size);
        if (_check.IsSupported)
        {
            Span<byte> actual = stackalloc byte[64];
            _check.GetValueAndReset(actual);
            if (!expected.SequenceEqual(actual[..expected.Length]))
                throw new InvalidDataException("The XZ data is corrupt: the check of a block does not match its data.");
        }

        UnpaddedSize = _header.Size + compressedSize + _check.Size;
    }

    public void Dispose() => Data.Dispose();
}
