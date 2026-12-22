// The XZ container, after the XZ file format specification and xz-utils (liblzma), which is in the public domain.
using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Hashing;
using Meziantou.Framework.Compression.Internals.Filters;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Encodes an XZ stream of LZMA2 blocks of at most <c>blockSize</c> bytes of data (0 for a single block on the calling thread,
/// or for blocks of the size of xz when several threads compress them), whose data goes through the filters first.
/// </summary>
internal sealed class XzWriter : CodecEncoderStream
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The stream does not own it")]
    private readonly Stream _output;
    private readonly LzmaEncoderSettings _settings;
    private readonly int _checkType;
    private readonly long _blockSize;
    private readonly XzFormat.Check _check;
    private readonly List<(ulong UnpaddedSize, ulong UncompressedSize)> _records = [];
    private readonly XzFilter[] _filters;
    private readonly Lzma2BlockCompressor? _compressor;
    private readonly Lzma2ChunkEncoder? _encoder;

    /// <summary>The first filter of the current block, or the encoder without filters.</summary>
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "It is a filter, which EndBlock disposes, or the encoder")]
    private Stream? _block;
    private int _blockHeaderSize;
    private long _blockUncompressedSize;
    private bool _disposed;

    public XzWriter(Stream output, LzmaEncoderSettings settings, int checkType, long blockSize, int maxDegreeOfParallelism = 1, IReadOnlyList<XzFilter>? filters = null)
    {
        _output = output;
        _settings = settings;
        _checkType = checkType;
        _blockSize = blockSize;
        _filters = filters is null ? [] : [.. filters];
        _check = new XzFormat.Check(checkType);

        Span<byte> header = stackalloc byte[XzFormat.StreamHeaderSize];
        XzFormat.HeaderMagic.CopyTo(header);
        header[6] = 0;
        header[7] = (byte)checkType;
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], Crc32.HashToUInt32(header.Slice(6, 2)));
        _output.Write(header);

        if (maxDegreeOfParallelism != 1)
        {
            // As xz: blocks of 3 times the dictionary
            _compressor = new Lzma2BlockCompressor(settings, blockSize > 0 ? blockSize : Math.Max(3L * settings.DictionarySize, 1 << 20), maxDegreeOfParallelism, checkType, WriteBlock, createFilter: _filters.Length > 0 ? CreateFilters : null);
        }
        else
        {
            _encoder = new Lzma2ChunkEncoder(output, settings);
        }
    }

    /// <summary>Creates the streams that apply the filters, in their order, and write the filtered data to <paramref name="output"/>.</summary>
    private Stream CreateFilters(Stream output)
    {
        var stream = output;
        for (var i = _filters.Length - 1; i >= 0; i--)
        {
            stream = _filters[i].CreateEncoder(stream, leaveOpen: stream == output);
        }

        return stream;
    }

    public override bool EncodePart(ReadOnlySpan<byte> data, out int consumed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _compressor is null ? base.EncodePart(data, out consumed) : _compressor.WritePart(data, out consumed);
    }

    public override bool FlushPart()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _compressor is not null && _compressor.FlushPart();
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_compressor is not null)
        {
            _compressor.Write(buffer);
            return;
        }

        while (!buffer.IsEmpty)
        {
            if (_block is null)
            {
                StartBlock();
            }

            var count = buffer.Length;
            if (_blockSize > 0)
            {
                count = (int)Math.Min(count, _blockSize - _blockUncompressedSize);
            }

            _block.Write(buffer[..count]);
            _check.Append(buffer[..count]);
            _blockUncompressedSize += count;
            buffer = buffer[count..];
            if (_blockSize > 0 && _blockUncompressedSize == _blockSize)
            {
                EndBlock();
            }
        }
    }

    /// <summary>
    /// Ends the current LZMA2 chunk, so that the data written so far can be decoded. It ends the current block when several
    /// threads compress, or with a BCJ filter: these filters keep the start of an instruction until the rest of it is known.
    /// </summary>
    public override void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _compressor?.Flush();
        if (_block is not null)
        {
            if (Array.Exists(_filters, static filter => filter.IsBranchFilter))
            {
                EndBlock();
            }
            else
            {
                _encoder!.FlushChunk();
            }
        }
    }

    /// <summary>Writes a compressed block. As xz does with several threads, its header has its sizes, so that a reader can decompress the blocks in parallel.</summary>
    private void WriteBlock(Lzma2Block block)
    {
        // The output does not have the end of the LZMA2 stream
        var compressedSize = block.Output.Length + 1;
        var length = WriteBlockHeader(compressedSize, block.UncompressedLength);
        block.Output.WriteTo(_output);
        Span<byte> end = [0, 0, 0, 0];
        _output.Write(end[..(1 + (int)((4 - (compressedSize & 3)) & 3))]);
        _output.Write(block.Check);
        _records.Add(((ulong)(length + compressedSize + block.Check.Length), (ulong)block.UncompressedLength));
    }

    /// <summary>Writes the header of a block: its size, the flags, the sizes of the block when they are known, the filters, the padding, and the CRC-32.</summary>
    /// <returns>The number of bytes of the header.</returns>
    private int WriteBlockHeader(long? compressedSize, long? uncompressedSize)
    {
        Span<byte> header = stackalloc byte[64];
        header.Clear();
        header[1] = (byte)(_filters.Length | (compressedSize is null ? 0 : 0x40) | (uncompressedSize is null ? 0 : 0x80));
        var length = 2;
        if (compressedSize is not null)
        {
            length += XzFormat.WriteVarInt(header[length..], (ulong)compressedSize);
        }

        if (uncompressedSize is not null)
        {
            length += XzFormat.WriteVarInt(header[length..], (ulong)uncompressedSize);
        }

        foreach (var filter in _filters)
        {
            length += filter.WriteFlags(header[length..]);
        }

        header[length++] = (byte)XzFormat.FilterLzma2;
        header[length++] = 1;
        header[length++] = LzmaConstants.GetLzma2DictionaryProperty((uint)_settings.DictionarySize);
        length = (length + 3) & ~3;
        header[0] = (byte)(length / 4); // With the CRC-32
        BinaryPrimitives.WriteUInt32LittleEndian(header[length..], Crc32.HashToUInt32(header[..length]));
        length += 4;
        _output.Write(header[..length]);
        return length;
    }

    [MemberNotNull(nameof(_block))]
    private void StartBlock()
    {
        Debug.Assert(_encoder is not null);
        if (_records.Count > 0)
        {
            _encoder.Reset();
        }

        _block = CreateFilters(_encoder);
        _blockHeaderSize = WriteBlockHeader(compressedSize: null, uncompressedSize: null);
        _blockUncompressedSize = 0;
    }

    private void EndBlock()
    {
        var encoder = _encoder!;
        if (_filters.Length > 0)
        {
            // The filters write the bytes they keep
            _block!.Dispose();
        }

        _block = null;
        encoder.Finish();
        _output.WriteByte(0);
        var compressedSize = encoder.CompressedLength + 1;
        Span<byte> buffer = stackalloc byte[64];
        var padding = (int)((4 - (compressedSize & 3)) & 3);
        buffer[..padding].Clear();
        _output.Write(buffer[..padding]);

        var checkSize = _check.Size;
        _check.GetValueAndReset(buffer);
        _output.Write(buffer[..checkSize]);
        _records.Add(((ulong)(_blockHeaderSize + compressedSize + checkSize), (ulong)_blockUncompressedSize));
    }

    private void WriteIndexAndFooter()
    {
        var index = new List<byte>(16 + (_records.Count * 8)) { 0 };
        Span<byte> number = stackalloc byte[10];
        AddVarInt(index, number, (ulong)_records.Count);
        foreach (var (unpaddedSize, uncompressedSize) in _records)
        {
            AddVarInt(index, number, unpaddedSize);
            AddVarInt(index, number, uncompressedSize);
        }

        while (index.Count % 4 != 0)
        {
            index.Add(0);
        }

        var indexBytes = index.ToArray();
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(crc, Crc32.HashToUInt32(indexBytes));
        _output.Write(indexBytes);
        _output.Write(crc);

        Span<byte> footer = stackalloc byte[XzFormat.StreamFooterSize];
        BinaryPrimitives.WriteUInt32LittleEndian(footer[4..], (uint)(((indexBytes.Length + 4) / 4) - 1));
        footer[8] = 0;
        footer[9] = (byte)_checkType;
        BinaryPrimitives.WriteUInt32LittleEndian(footer, Crc32.HashToUInt32(footer.Slice(4, 6)));
        XzFormat.FooterMagic.CopyTo(footer[10..]);
        _output.Write(footer);

        static void AddVarInt(List<byte> list, Span<byte> buffer, ulong value)
        {
            var length = XzFormat.WriteVarInt(buffer, value);
            foreach (var b in buffer[..length])
            {
                list.Add(b);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                if (!IsAborted)
                {
                    if (_block is not null)
                    {
                        EndBlock();
                    }

                    _compressor?.Flush();
                    WriteIndexAndFooter();
                    _output.Flush();
                }
            }
            finally
            {
                _compressor?.Dispose();
                _encoder?.Dispose();
                _check.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
