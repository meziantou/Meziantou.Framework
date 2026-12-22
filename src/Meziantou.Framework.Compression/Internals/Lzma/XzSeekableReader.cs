using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Decodes XZ data with random access: the indexes of the streams give the position of the blocks, and a read decodes the
/// block that contains the position from its start. The indexes are read by the first operation that needs them.
/// </summary>
internal sealed class XzSeekableReader : ReadOnlyStreamBase
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The caller owns it")]
    private readonly Stream _stream;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The caller owns it")]
    private readonly LzmaInputBuffer _input;

    private readonly long _start;
    private readonly long _maxMemoryUsage;
    private readonly bool _throwOnUnsupportedCheck;
    private readonly byte[] _skipBuffer = new byte[1 << 14];
    private List<Block>? _blocks;
    private long _length;
    private long _position;
    private Block _currentBlock;
    private XzBlockDecoder? _current;
    private bool _currentDataEnded;
    private XzFormat.Check? _check;
    private int _checkType;
    private bool _disposed;

    /// <param name="stream">The stream that contains the XZ data, from its current position to its end.</param>
    /// <param name="input">The buffer over <paramref name="stream"/>, which was not read. The caller owns it.</param>
    /// <param name="maxMemoryUsage">The number of bytes the decoder may allocate for its window. It also limits the list of the blocks.</param>
    /// <param name="throwOnUnsupportedCheck">Whether to throw when the integrity check of a stream cannot be verified.</param>
    public XzSeekableReader(Stream stream, LzmaInputBuffer input, long maxMemoryUsage, bool throwOnUnsupportedCheck)
    {
        _stream = stream;
        _input = input;
        _start = stream.Position;
        _maxMemoryUsage = maxMemoryUsage;
        _throwOnUnsupportedCheck = throwOnUnsupportedCheck;
    }

    /// <summary>What the decoder needs before it can continue.</summary>
    private enum Need
    {
        /// <summary>Nothing: the position is at the end of the data.</summary>
        None,

        /// <summary>The bytes that were requested from the input.</summary>
        Input,

        /// <summary>A read of the data of the current block.</summary>
        BlockData,
    }

    public override bool CanSeek => true;

    public override long Length
    {
        get
        {
            EnsureIndex();
            return _length;
        }
    }

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var start = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => Length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin), origin, "The origin is not supported."),
        };

        if (offset < -start)
            throw new IOException("An attempt was made to move the position before the beginning of the stream.");

        _position = checked(start + offset);
        return _position;
    }

    /// <summary>The failures are not remembered, because the other blocks may be valid: a block that failed is decoded again from its start when it is read again.</summary>
    protected override bool IsPermanentFailure(Exception exception) => false;

    protected override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        EnsureIndex();
        try
        {
            while (true)
            {
                switch (PrepareBlock())
                {
                    case Need.None:
                        return 0;

                    case Need.Input:
                        _input.Fill();
                        break;

                    default:
                        var destination = TryGetReadLength(buffer.Length, out var length) ? buffer[..length] : _skipBuffer.AsSpan(0, length);
                        var read = _current!.Data.Read(destination);
                        if (EndBlockRead(destination[..read]))
                            return read;

                        break;
                }
            }
        }
        catch (Exception ex) when (base.IsPermanentFailure(ex))
        {
            CloseBlock();
            throw;
        }
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        if (_blocks is null)
        {
            await LoadIndexAsync(isAsync: true, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (PrepareBlock())
                {
                    case Need.None:
                        return 0;

                    case Need.Input:
                        await _input.FillAsync(cancellationToken).ConfigureAwait(false);
                        break;

                    default:
                        var destination = TryGetReadLength(buffer.Length, out var length) ? buffer[..length] : _skipBuffer.AsMemory(0, length);
                        var read = await _current!.Data.ReadAsync(destination, cancellationToken).ConfigureAwait(false);
                        if (EndBlockRead(destination.Span[..read]))
                            return read;

                        break;
                }
            }
        }
        catch (Exception ex) when (base.IsPermanentFailure(ex))
        {
            CloseBlock();
            throw;
        }
    }

    /// <summary>Opens the block that contains the position, after verifying the end of the previous one when all its data was read.</summary>
    private Need PrepareBlock()
    {
        while (true)
        {
            if (_current is null)
            {
                if (_position >= _length)
                    return Need.None;

                _currentBlock = FindBlock(_position);
                _input.Seek(_currentBlock.CompressedOffset, _start);
                if (!_input.IsBuffered(1))
                    return Need.Input;

                if (_input.Available == 0 || _input.AvailableSpan[0] == 0)
                    throw IndexMismatch();

                var headerSize = XzBlockHeader.GetSize(_input.AvailableSpan[0]);
                if (!_input.IsBuffered(headerSize))
                    return Need.Input;

                var header = XzBlockHeader.Parse(_input.ReadExactly(headerSize));
                if (_check is null || _checkType != _currentBlock.CheckType)
                {
                    _check?.Dispose();
                    _check = new XzFormat.Check(_currentBlock.CheckType);
                    _checkType = _currentBlock.CheckType;
                }

                _current = new XzBlockDecoder(header, _input, _check, _maxMemoryUsage);
                _currentDataEnded = false;
                return Need.BlockData;
            }

            if (_currentDataEnded)
            {
                if (!_input.IsBuffered(_current.TrailerSize))
                    return Need.Input;

                _current.ReadTrailer();
                if (_current.UnpaddedSize != _currentBlock.UnpaddedSize)
                    throw IndexMismatch();

                _current.Dispose();
                _current = null;
                continue;
            }

            // When all the data of the block was read, the next read finds its end, and its check is verified
            var offset = _position - _currentBlock.UncompressedOffset;
            if (_current.UncompressedSize == _currentBlock.UncompressedSize || (offset >= _current.UncompressedSize && offset < _currentBlock.UncompressedSize))
                return Need.BlockData;

            CloseBlock();
        }
    }

    /// <summary>Gets the number of bytes to read from the current block.</summary>
    /// <returns><see langword="true"/> to read the data at the position, <see langword="false"/> to skip the data before it, or to find the end of the block.</returns>
    private bool TryGetReadLength(int bufferLength, out int length)
    {
        var decoded = _current!.UncompressedSize;
        var remaining = _currentBlock.UncompressedSize - decoded;
        var skipped = _position - _currentBlock.UncompressedOffset - decoded;
        if (remaining == 0)
        {
            length = 1;
            return false;
        }

        if (skipped > 0)
        {
            length = (int)Math.Min(skipped, _skipBuffer.Length);
            return false;
        }

        length = (int)Math.Min(remaining, bufferLength);
        return true;
    }

    /// <summary>Adds the data that was read from the current block to its check.</summary>
    /// <returns><see langword="true"/> when the data is at the position, which moves after it.</returns>
    private bool EndBlockRead(ReadOnlySpan<byte> data)
    {
        // The data must end where the index says
        if (data.IsEmpty != (_current!.UncompressedSize == _currentBlock.UncompressedSize))
            throw IndexMismatch();

        if (data.IsEmpty)
        {
            _currentDataEnded = true;
            return false;
        }

        var isSkipped = _position > _currentBlock.UncompressedOffset + _current.UncompressedSize;
        _current.Append(data);
        if (isSkipped)
            return false;

        _position += data.Length;
        return true;
    }

    private void CloseBlock()
    {
        _current?.Dispose();
        _current = null;

        // The check contains the data of the block
        _check?.Dispose();
        _check = null;
    }

    private Block FindBlock(long position)
    {
        var blocks = CollectionsMarshal.AsSpan(_blocks);
        var start = 0;
        var end = blocks.Length - 1;
        while (start < end)
        {
            var middle = (start + end + 1) / 2;
            if (blocks[middle].UncompressedOffset <= position)
            {
                start = middle;
            }
            else
            {
                end = middle - 1;
            }
        }

        return blocks[start];
    }

    private void EnsureIndex()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_blocks is null)
        {
            // Nothing is awaited: the task is completed
            LoadIndexAsync(isAsync: false, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>Reads the indexes of the streams, from the last stream to the first one: the size of a stream is only known from its end.</summary>
    private async ValueTask LoadIndexAsync(bool isAsync, CancellationToken cancellationToken)
    {
        var blocks = new List<Block>();
        var end = _stream.Length - _start;
        if (end <= 0)
            throw new InvalidDataException("Unexpected end of data.");

        long streamPadding = 0;
        while (end > 0)
        {
            // Skip the stream padding
            var tailLength = (int)Math.Min(end, 1024);
            _input.Seek(end - tailLength, _start);
            await BufferAsync(tailLength).ConfigureAwait(false);
            var padding = tailLength - 1 - _input.ReadExactly(tailLength).LastIndexOfAnyExcept((byte)0);
            streamPadding += padding;
            end -= padding;
            if (padding == tailLength)
                continue;

            if (streamPadding % 4 != 0)
                throw new InvalidDataException("The XZ data is corrupt: the stream padding is not a multiple of 4 bytes.");

            var streamStart = await LoadStreamIndexAsync(end).ConfigureAwait(false);
            end = streamStart;
            streamPadding = 0;
        }

        if (streamPadding > 0)
            throw new InvalidDataException("The data is not in the XZ format.");

        blocks.Reverse();
        _length = SetUncompressedOffsets(blocks);
        _blocks = blocks;

        async ValueTask BufferAsync(int count)
        {
            while (!_input.IsBuffered(count))
            {
                await FillAsync().ConfigureAwait(false);
            }
        }

        ValueTask FillAsync()
        {
            if (isAsync)
                return _input.FillAsync(cancellationToken);

            _input.Fill();
            return ValueTask.CompletedTask;
        }

        // Adds the blocks of the stream that ends at a position, in the reverse order, and returns the start of the stream
        async ValueTask<long> LoadStreamIndexAsync(long streamEnd)
        {
            var footerStart = streamEnd - XzFormat.StreamFooterSize;
            if (footerStart < XzFormat.StreamHeaderSize)
                throw new InvalidDataException("The data is not in the XZ format.");

            _input.Seek(footerStart, _start);
            await BufferAsync(XzFormat.StreamFooterSize).ConfigureAwait(false);
            var indexStart = footerStart - XzFormat.ParseStreamFooter(_input.ReadExactly(XzFormat.StreamFooterSize), out var checkType);
            if (indexStart < XzFormat.StreamHeaderSize)
                throw IndexMismatch();

            _input.Seek(indexStart, _start);
            var index = new XzIndexReader(_input);
            while (!index.TryReadCount())
            {
                await FillAsync().ConfigureAwait(false);
            }

            var firstBlock = blocks.Count;
            long blocksSize = 0;
            while (index.RemainingRecords > 0)
            {
                ulong unpaddedSize;
                ulong uncompressedSize;
                while (!index.TryReadRecord(out unpaddedSize, out uncompressedSize))
                {
                    await FillAsync().ConfigureAwait(false);
                }

                // The blocks are between the stream header and the index
                if (unpaddedSize == 0 || unpaddedSize > (ulong)(indexStart - XzFormat.StreamHeaderSize - blocksSize) || uncompressedSize > long.MaxValue)
                    throw IndexMismatch();

                if (uncompressedSize > 0)
                {
                    AddBlock(new Block(blocksSize, (long)unpaddedSize, UncompressedOffset: 0, (long)uncompressedSize, checkType));
                }

                blocksSize += ((long)unpaddedSize + 3) & ~3L;
            }

            while (!index.TryReadEnd(checkType))
            {
                await FillAsync().ConfigureAwait(false);
            }

            var blocksStart = indexStart - blocksSize;
            if (blocksStart < XzFormat.StreamHeaderSize)
                throw IndexMismatch();

            _input.Seek(blocksStart - XzFormat.StreamHeaderSize, _start);
            await BufferAsync(XzFormat.StreamHeaderSize).ConfigureAwait(false);
            if (XzFormat.ParseStreamHeader(_input.ReadExactly(XzFormat.StreamHeaderSize)) != checkType)
                throw new InvalidDataException("The XZ data is corrupt: the flags of the stream footer do not match the stream header.");

            if (_throwOnUnsupportedCheck && !XzFormat.Check.IsTypeSupported(checkType))
                throw XzFormat.UnsupportedCheck(checkType);

            foreach (ref var block in CollectionsMarshal.AsSpan(blocks)[firstBlock..])
            {
                block = block with { CompressedOffset = blocksStart + block.CompressedOffset };
            }

            blocks.Reverse(firstBlock, blocks.Count - firstBlock);
            return blocksStart - XzFormat.StreamHeaderSize;
        }

        void AddBlock(Block block)
        {
            // The list doubles, and copies its content
            if (blocks.Count == blocks.Capacity && blocks.Count * 3L * Marshal.SizeOf<Block>() > _maxMemoryUsage)
                throw new InvalidDataException($"The index of the XZ data needs more than the maximum memory usage ({_maxMemoryUsage} bytes).");

            blocks.Add(block);
        }
    }

    private static long SetUncompressedOffsets(List<Block> blocks)
    {
        long offset = 0;
        foreach (ref var block in CollectionsMarshal.AsSpan(blocks))
        {
            block = block with { UncompressedOffset = offset };
            offset += block.UncompressedSize;
            if (offset < 0)
                throw new InvalidDataException("The XZ data is corrupt: the uncompressed size is too large.");
        }

        return offset;
    }

    private static InvalidDataException IndexMismatch() => new("The XZ data is corrupt: the index does not match the blocks.");

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            CloseBlock();
        }

        base.Dispose(disposing);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Block(long CompressedOffset, long UnpaddedSize, long UncompressedOffset, long UncompressedSize, int CheckType);
}
