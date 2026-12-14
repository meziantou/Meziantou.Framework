using System.Buffers;
using System.IO.Hashing;
using System.Numerics;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.BZip2;

/// <summary>
/// Encodes bzip2 data, as bzip2 does: the runs of 4 to 255 equal bytes are shortened, the blocks are compressed by
/// <see cref="BZip2BlockCompressor"/>, and the stream ends with its combined CRC when the encoder is disposed.
/// </summary>
internal sealed class BZip2EncoderStream : WriteOnlyStreamBase
{
    // As 7-Zip, the smaller blocks are not split
    private const int MinSplitLength = 1024;

    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly int _blockSize100k;
    private readonly bool _randomize;
    private readonly int _passes;
    private byte[] _block;
    private readonly int _maxBlockLength;
    private readonly BZip2BitWriter _writer = new();
    private readonly BZip2BlockCompressor _compressor = new();
    private int _blockLength;
    private readonly Crc32 _blockCrc = new(BZip2Constants.CrcParameters);
    private readonly Crc32 _partCrc = new(BZip2Constants.CrcParameters);
    private uint _streamCrc;
    private int _runByte = -1;
    private int _runLength;
    private bool _headerWritten;
    private bool _disposed;

    /// <param name="output">The stream the compressed data are written to.</param>
    /// <param name="blockSize100k">The size of the blocks, in hundreds of kB (1 to 9).</param>
    /// <param name="leaveOpen">Whether <paramref name="output"/> stays open when the encoder is disposed.</param>
    /// <param name="randomize">Whether the blocks are randomized as bzip2 0.9.0 did (to test the decoders).</param>
    /// <param name="passes">
    /// The number of passes of 7-Zip. From 2, the blocks are compressed with every number of Huffman tables, and also as two
    /// halves with one pass less: the smallest result is kept.
    /// </param>
    public BZip2EncoderStream(Stream output, int blockSize100k, bool leaveOpen, bool randomize = false, int passes = 1)
    {
        // The blocks are randomized before they are split
        if (randomize && passes > 1)
            throw new ArgumentException("The randomized blocks cannot be compressed with several passes.", nameof(passes));

        _output = output;
        _leaveOpen = leaveOpen;
        _blockSize100k = blockSize100k;
        _randomize = randomize;
        _passes = passes;

        // The rented array can be longer than the block
        var blockSize = blockSize100k * BZip2Constants.BlockSizeUnit;
        _block = ArrayPool<byte>.Shared.Rent(blockSize);

        // As bzip2, the block ends when it has fewer than 19 free bytes: a run takes at most 5 bytes
        _maxBlockLength = blockSize - 19;
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // A block holds consecutive bytes of the input, and the run in progress at the end of a call goes to the block in progress
        // (a block ends only after a run is added): the CRC of the block is computed on the input, which is faster than per run
        var hashed = 0;
        var runByte = _runByte;
        var runLength = _runLength;
        for (var i = 0; i < buffer.Length; i++)
        {
            var value = buffer[i];
            if (value == runByte && runLength < 255)
            {
                runLength++;
                continue;
            }

            if (runByte >= 0)
            {
                AddRun((byte)runByte, runLength);
                if (_blockLength >= _maxBlockLength)
                {
                    // The block ends with the run that ends before this byte
                    _blockCrc.Append(buffer[hashed..i]);
                    hashed = i;
                    CompressBlock();
                }
            }

            runByte = value;
            runLength = 1;
        }

        _blockCrc.Append(buffer[hashed..]);
        _runByte = runByte;
        _runLength = runLength;
    }

    private void AddRun(byte value, int length)
    {
        var block = _block;
        if (length < 4)
        {
            block.AsSpan(_blockLength, length).Fill(value);
            _blockLength += length;
            return;
        }

        block.AsSpan(_blockLength, 4).Fill(value);
        block[_blockLength + 4] = (byte)(length - 4);
        _blockLength += 5;
    }

    private void CompressBlock()
    {
        WriteHeader();
        if (_blockLength is 0)
            return;

        var crc = _blockCrc.GetCurrentHashAsUInt32();
        if (_randomize)
        {
            Randomize();
        }

        CompressBlock(_block.AsSpan(0, _blockLength), crc, _passes);
        _writer.WriteTo(_output);
        _blockLength = 0;
        _blockCrc.Reset();
    }

    /// <summary>Compresses a part of the block as one block, or as several ones when they are smaller.</summary>
    private void CompressBlock(ReadOnlySpan<byte> block, uint crc, int passes)
    {
        var splitSize = long.MaxValue;
        var streamCrc = _streamCrc;
        var start = _writer.Save();
        if (passes > 1 && block.Length >= MinSplitLength && FindSplit(block) is var split && split < block.Length)
        {
            CompressBlock(block[..split], ComputeCrc(block[..split]), passes - 1);
            CompressBlock(block[split..], ComputeCrc(block[split..]), passes - 1);
            splitSize = _writer.GetBitCountSince(start);
        }

        if (_compressor.Analyze(block, optimizeTableCount: _passes > 1) >= splitSize)
            return;

        _writer.Restore(start);
        _streamCrc = BitOperations.RotateLeft(streamCrc, 1) ^ crc;
        _compressor.Write(crc, _randomize, _writer);
    }

    /// <summary>Finds where the second half of a block can start: not inside a run, nor between a run and its length.</summary>
    private static int FindSplit(ReadOnlySpan<byte> block)
    {
        var split = block.Length / 2;
        while (split < block.Length && (block[split] == block[split - 1] || block[split - 1] == block[split - 2]))
        {
            split++;
        }

        return split;
    }

    /// <summary>Computes the CRC of the bytes a block decompresses to, whose runs of 4 bytes are followed by the number of bytes to repeat.</summary>
    private uint ComputeCrc(ReadOnlySpan<byte> block)
    {
        _partCrc.Reset();
        var hashed = 0;
        var runLength = 1;
        Span<byte> run = stackalloc byte[byte.MaxValue];
        for (var i = 1; i < block.Length; i++)
        {
            runLength = block[i] == block[i - 1] ? runLength + 1 : 1;
            if (runLength is 4)
            {
                _partCrc.Append(block[hashed..(i + 1)]);
                i++;
                run[..block[i]].Fill(block[i - 1]);
                _partCrc.Append(run[..block[i]]);
                hashed = i + 1;

                // The next byte starts a run, even when it is equal to the length
                i++;
                runLength = 1;
            }
        }

        _partCrc.Append(block[hashed..]);
        return _partCrc.GetCurrentHashAsUInt32();
    }

    private void Randomize()
    {
        var countdown = 0;
        var index = 0;
        for (var i = 0; i < _blockLength; i++)
        {
            if (countdown is 0)
            {
                countdown = BZip2Constants.RandomNumbers[index];
                index = (index + 1) & 511;
            }

            countdown--;
            if (countdown is 1)
            {
                _block[i] ^= 1;
            }
        }
    }

    private void WriteHeader()
    {
        if (_headerWritten)
            return;

        _headerWritten = true;
        _writer.Write(8, 'B');
        _writer.Write(8, 'Z');
        _writer.Write(8, 'h');
        _writer.Write(8, (uint)('0' + _blockSize100k));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                if (_runByte >= 0)
                {
                    AddRun((byte)_runByte, _runLength);
                    _runByte = -1;
                }

                CompressBlock();
                _writer.Write(24, (uint)(BZip2Constants.EndOfStreamMagic >> 24));
                _writer.Write(24, (uint)(BZip2Constants.EndOfStreamMagic & 0xFFFFFF));
                _writer.Write(32, _streamCrc);
                _writer.WriteFinalTo(_output);
                _output.Flush();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(_block);
                _block = [];
                _writer.Release();
                if (!_leaveOpen)
                {
                    _output.Dispose();
                }
            }
        }

        _disposed = true;
        base.Dispose(disposing);
    }
}
