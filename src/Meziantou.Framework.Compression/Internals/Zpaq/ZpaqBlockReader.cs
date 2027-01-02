using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// Reads the structure of a ZPAQ stream: the blocks, and their segments. The data of a segment are decoded with
/// <see cref="ReadSegmentAsync"/>, or skipped without decoding them with <see cref="SkipSegmentAsync"/>.
/// </summary>
internal sealed class ZpaqBlockReader : IDisposable
{
    /// <summary>The first bytes of a block that follows other data.</summary>
    public static ReadOnlySpan<byte> LocatorTag => [0x37, 0x6B, 0x53, 0x74, 0xA0, 0x31, 0x83, 0xD3, 0x8C, 0xB2, 0x28, 0xB0, 0xD3];

    /// <summary>The first bytes of a block, followed by its level.</summary>
    public static ReadOnlySpan<byte> BlockSignature => "zPQ"u8;

    public const int HashLength = 20;

    /// <summary>The maximum length of a name or of a comment.</summary>
    public const int MaxTextLength = 65535;

    private const int BufferSize = 64 * 1024;
    private const byte SegmentStart = 1;
    private const byte BlockEnd = 255;
    private const byte SegmentEndWithHash = 253;
    private const byte SegmentEnd = 254;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The caller owns it")]
    private readonly Stream _stream;
    private readonly DecoderInputBuffer _input;

    // The position in the stream of the end of the buffered data
    private long _endPosition;
    private ZpaqBlockHeader? _header;

    /// <param name="stream">The stream, which is not disposed.</param>
    /// <param name="position">The position in the archive of the next byte of <paramref name="stream"/>.</param>
    public ZpaqBlockReader(Stream stream, long position = 0)
    {
        _stream = stream;
        _endPosition = position;
        _input = new DecoderInputBuffer(stream, BufferSize);
    }

    /// <summary>Gets the position of the next byte to read.</summary>
    public long Position => _endPosition - Available;

    /// <summary>Gets the position of the first byte of the current block, its locator tag included.</summary>
    public long BlockPosition { get; private set; }

    /// <summary>Gets a value indicating whether the end of the stream is reached: the next bytes, if any, are buffered.</summary>
    public bool IsEndOfStream => _input.IsEndOfStream;

    /// <summary>Gets the header of the current block.</summary>
    public ZpaqBlockHeader Header => _header ?? throw new InvalidOperationException("There is no current block.");

    private int Available => _input.End - _input.Position;

    private ReadOnlySpan<byte> AvailableData => _input.Buffer.AsSpan(_input.Position, Available);

    /// <summary>Moves to a position of the stream, which must be seekable. The next operation is <see cref="ReadBlockAsync"/>.</summary>
    public void Seek(long position)
    {
        _header = null;
        if (position >= Position && position <= _endPosition)
        {
            _input.Position += (int)(position - Position);
            return;
        }

        _stream.Position = position;
        _input.Reset();
        _endPosition = position;
    }

    /// <summary>
    /// Reads the header of the next block. The data that are not a block are skipped: a block that follows them has a locator
    /// tag.
    /// </summary>
    /// <returns><see langword="false"/> when there is no other block.</returns>
    /// <exception cref="InvalidDataException">The header of the block is not valid.</exception>
    public async ValueTask<bool> ReadBlockAsync(bool async, CancellationToken cancellationToken)
    {
        _header = null;
        BlockPosition = Position;
        if (!await EnsureAvailableAsync(BlockSignature.Length, async, cancellationToken).ConfigureAwait(false))
            return false;

        if (!AvailableData.StartsWith(BlockSignature) && !await FindLocatorTagAsync(async, cancellationToken).ConfigureAwait(false))
            return false;

        _input.Position += BlockSignature.Length;
        var level = await ReadByteAsync(async, cancellationToken).ConfigureAwait(false);
        if (level is not (1 or 2))
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The level {level} of a ZPAQ block is not supported."));

        if (await ReadByteAsync(async, cancellationToken).ConfigureAwait(false) is not 1)
            throw new InvalidDataException("The type of the programs of a ZPAQ block is not supported.");

        int length = await ReadByteAsync(async, cancellationToken).ConfigureAwait(false);
        length += await ReadByteAsync(async, cancellationToken).ConfigureAwait(false) << 8;
        var data = new byte[length];
        await ReadAsync(data, async, cancellationToken).ConfigureAwait(false);
        _header = ZpaqBlockHeader.Parse(data, level);
        return true;
    }

    /// <summary>Reads the name and the comment of the next segment of the block.</summary>
    /// <returns><see langword="null"/> at the end of the block.</returns>
    public async ValueTask<ZpaqSegmentHeader?> ReadSegmentHeaderAsync(bool async, CancellationToken cancellationToken)
    {
        switch (await ReadByteAsync(async, cancellationToken).ConfigureAwait(false))
        {
            case BlockEnd:
                _header = null;
                return null;

            case SegmentStart:
                var name = await ReadTextAsync(async, cancellationToken).ConfigureAwait(false);
                var comment = await ReadTextAsync(async, cancellationToken).ConfigureAwait(false);
                if (await ReadByteAsync(async, cancellationToken).ConfigureAwait(false) is not 0)
                    throw new InvalidDataException("The header of a segment of a ZPAQ block is not valid.");

                return new ZpaqSegmentHeader(name, comment);

            default:
                throw new InvalidDataException("A segment of a ZPAQ block is not valid.");
        }
    }

    /// <summary>
    /// Decodes bytes of the current segment, with the decoder of the block. <see cref="ReadSegmentEndAsync"/> follows once
    /// <see cref="ZpaqBlockDecoder.IsSegmentCompleted"/> is set.
    /// </summary>
    /// <returns>The number of bytes written in <paramref name="output"/>: 0 at the end of the segment.</returns>
    public async ValueTask<int> ReadSegmentAsync(ZpaqBlockDecoder decoder, Memory<byte> output, bool async, CancellationToken cancellationToken)
    {
        while (true)
        {
            var written = DecodeSegment(decoder, output.Span);
            if (written > 0 || decoder.IsSegmentCompleted || output.IsEmpty)
                return written;

            await FillAsync(async, cancellationToken).ConfigureAwait(false);
        }
    }

    private int DecodeSegment(ZpaqBlockDecoder decoder, Span<byte> output)
    {
        var position = _input.Position;
        var written = decoder.Decode(_input.Buffer.AsSpan(0, _input.End), ref position, _input.IsEndOfStream, output);
        _input.Position = position;
        return written;
    }

    /// <summary>Skips the data of the current segment.</summary>
    public async ValueTask SkipSegmentAsync(bool async, CancellationToken cancellationToken)
    {
        if (Header.ComponentCount is 0)
        {
            // The data are blocks, each after its length. The length of the last one is 0.
            var lengthBytes = new byte[4];
            while (true)
            {
                await ReadAsync(lengthBytes, async, cancellationToken).ConfigureAwait(false);
                var length = BinaryPrimitives.ReadUInt32BigEndian(lengthBytes);
                if (length is 0)
                    return;

                await SkipAsync(length, async, cancellationToken).ConfigureAwait(false);
            }
        }

        // The data end with 4 zeros, and have no other sequence of 4 zeros
        while (true)
        {
            var index = AvailableData.IndexOf((ReadOnlySpan<byte>)[0, 0, 0, 0]);
            if (index >= 0)
            {
                _input.Position += index + 4;
                break;
            }

            _input.Position += Math.Max(0, Available - 3);
            await FillOrThrowAsync(async, cancellationToken).ConfigureAwait(false);
        }

        // The data can end with zeros too
        while (true)
        {
            if (Available is 0)
            {
                await FillOrThrowAsync(async, cancellationToken).ConfigureAwait(false);
            }
            else if (_input.Buffer[_input.Position] is 0)
            {
                _input.Position++;
            }
            else
            {
                return;
            }
        }
    }

    /// <summary>Reads the end of a segment, after its data.</summary>
    /// <returns>The SHA-1 of the decoded data, or <see langword="null"/> when the archive does not store it.</returns>
    public async ValueTask<byte[]?> ReadSegmentEndAsync(bool async, CancellationToken cancellationToken)
    {
        switch (await ReadByteAsync(async, cancellationToken).ConfigureAwait(false))
        {
            case SegmentEnd:
                return null;

            case SegmentEndWithHash:
                var hash = new byte[HashLength];
                await ReadAsync(hash, async, cancellationToken).ConfigureAwait(false);
                return hash;

            default:
                throw new InvalidDataException("The end of a segment of a ZPAQ block is not valid.");
        }
    }

    /// <summary>Moves to the block that follows the next locator tag.</summary>
    private async ValueTask<bool> FindLocatorTagAsync(bool async, CancellationToken cancellationToken)
    {
        var tagLength = LocatorTag.Length + BlockSignature.Length;
        while (true)
        {
            var index = AvailableData.IndexOf(LocatorTag);
            if (index < 0)
            {
                _input.Position += Math.Max(0, Available - LocatorTag.Length + 1);
            }
            else
            {
                _input.Position += index;
                if (Available >= tagLength)
                {
                    if (AvailableData[LocatorTag.Length..].StartsWith(BlockSignature))
                    {
                        BlockPosition = Position;
                        _input.Position += LocatorTag.Length;
                        return true;
                    }

                    _input.Position++;
                    continue;
                }
            }

            if (!await FillAsync(async, cancellationToken).ConfigureAwait(false))
                return false;
        }
    }

    private async ValueTask<byte[]> ReadTextAsync(bool async, CancellationToken cancellationToken)
    {
        var length = 0;
        while (true)
        {
            var index = AvailableData[length..].IndexOf((byte)0);
            if (index >= 0)
            {
                length += index;
                break;
            }

            length = Available;
            if (length > MaxTextLength)
                break;

            await FillOrThrowAsync(async, cancellationToken).ConfigureAwait(false);
        }

        if (length > MaxTextLength)
            throw new InvalidDataException("A name or a comment of a ZPAQ block is too long.");

        var result = AvailableData[..length].ToArray();
        _input.Position += length + 1;
        return result;
    }

    private async ValueTask<byte> ReadByteAsync(bool async, CancellationToken cancellationToken)
    {
        if (Available is 0)
        {
            await FillOrThrowAsync(async, cancellationToken).ConfigureAwait(false);
        }

        return _input.Buffer[_input.Position++];
    }

    private async ValueTask ReadAsync(Memory<byte> destination, bool async, CancellationToken cancellationToken)
    {
        while (!destination.IsEmpty)
        {
            if (Available is 0)
            {
                await FillOrThrowAsync(async, cancellationToken).ConfigureAwait(false);
            }

            var length = Math.Min(Available, destination.Length);
            AvailableData[..length].CopyTo(destination.Span);
            _input.Position += length;
            destination = destination[length..];
        }
    }

    private async ValueTask SkipAsync(long count, bool async, CancellationToken cancellationToken)
    {
        if (count > Available && _stream.CanSeek)
        {
            var position = Position + count;
            if (position > _stream.Length)
                throw new InvalidDataException("Unexpected end of data.");

            _stream.Position = position;
            _input.Reset();
            _endPosition = position;
            return;
        }

        while (count > 0)
        {
            if (Available is 0)
            {
                await FillOrThrowAsync(async, cancellationToken).ConfigureAwait(false);
            }

            var length = (int)Math.Min(Available, count);
            _input.Position += length;
            count -= length;
        }
    }

    private async ValueTask<bool> EnsureAvailableAsync(int count, bool async, CancellationToken cancellationToken)
    {
        while (Available < count)
        {
            if (!await FillAsync(async, cancellationToken).ConfigureAwait(false))
                return false;
        }

        return true;
    }

    private async ValueTask FillOrThrowAsync(bool async, CancellationToken cancellationToken)
    {
        if (!await FillAsync(async, cancellationToken).ConfigureAwait(false))
            throw new InvalidDataException("Unexpected end of data.");
    }

    /// <summary>Reads more data. Returns <see langword="false"/> at the end of the stream.</summary>
    private async ValueTask<bool> FillAsync(bool async, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_input.IsEndOfStream)
            return false;

        var available = Available;
        if (async)
        {
            await _input.FillAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            _input.Fill();
        }

        _endPosition += Available - available;
        return !_input.IsEndOfStream;
    }

    public void Dispose() => _input.Dispose();
}
