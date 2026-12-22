using System.Buffers.Binary;
using System.Numerics;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zstandard;

/// <summary>
/// Decompresses Zstandard frames (RFC 8878). The stream reads the structure of the data (the headers of the frames and of the
/// blocks), so that every runtime rejects the same data, and gives the blocks to a <see cref="ZstandardFrameDecoder"/>. It
/// returns the content of a block before it needs the next one.
/// </summary>
internal sealed class ZstandardDecoderStream : ReadOnlyStreamBase
{
    private const int MagicLength = 4;
    private const int SkippableFrameHeaderLength = 8;
    private const int ChecksumLength = 4;
    private const int MinBufferLength = 16 * 1024;

    private readonly Stream _stream;
    private readonly ZstandardFrameDecoder _decoder;
    private readonly long _maxMemoryUsage;
    private readonly bool _leaveOpen;

    // The input that is read and not decoded yet
    private byte[] _buffer = [];
    private int _position;
    private int _end;
    private bool _hasReadData;

    // What the next bytes of the input are, and the number of bytes to decode it
    private State _state = State.FrameStart;
    private int _needed = MagicLength;
    private long _skippableLength;
    private ZstdDecoder.FrameHeader _header;
    private int _blockHeader;
    private bool _disposed;

    /// <param name="stream">The compressed data.</param>
    /// <param name="decoder">The decoder of the frames, disposed with the stream.</param>
    /// <param name="maxMemoryUsage">The maximum size of the window of a frame.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the stream is disposed.</param>
    public ZstandardDecoderStream(Stream stream, ZstandardFrameDecoder decoder, long maxMemoryUsage, bool leaveOpen)
    {
        _stream = stream;
        _decoder = decoder;
        _maxMemoryUsage = maxMemoryUsage;
        _leaveOpen = leaveOpen;
    }

    private enum State
    {
        /// <summary>The magic number of a frame or of a skippable frame, or the end of the data.</summary>
        FrameStart,
        SkippableFrameHeader,
        SkippableFrameContent,
        FrameHeaderDescriptor,
        FrameHeader,
        BlockHeader,
        Block,
        Checksum,
        Ended,
    }

    private int Available => _end - _position;

    protected override int ReadCore(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
            return 0;

        while (true)
        {
            if (TryRead(buffer, out var read))
                return read;

            PrepareBuffer();
            OnRead(_stream.Read(_buffer, _end, _buffer.Length - _end));
        }
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.IsEmpty)
            return 0;

        while (true)
        {
            if (TryRead(buffer.Span, out var read))
                return read;

            PrepareBuffer();
            OnRead(await _stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false));
        }
    }

    /// <summary>Decodes the input until there is content to return, or until the end of the data.</summary>
    /// <returns><see langword="false"/> when more input is needed.</returns>
    private bool TryRead(Span<byte> buffer, out int read)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (true)
        {
            read = _state is State.Ended ? 0 : _decoder.Read(buffer);
            if (read > 0 || _state is State.Ended)
                return true;

            if (_state is State.SkippableFrameContent)
            {
                var count = (int)Math.Min(_skippableLength, Available);
                _position += count;
                _skippableLength -= count;
                if (_skippableLength > 0)
                    return false;

                MoveTo(State.FrameStart, MagicLength);
            }

            if (Available < _needed)
                return false;

            Decode(_buffer.AsMemory(_position, _needed));
        }
    }

    /// <summary>Decodes the next part of the data. A part whose length depends on its first bytes stays in the input until its length is known.</summary>
    private void Decode(ReadOnlyMemory<byte> data)
    {
        switch (_state)
        {
            case State.FrameStart:
                var magic = BinaryPrimitives.ReadUInt32LittleEndian(data.Span);
                if (ZstdDecoder.IsSkippableFrameMagic(magic))
                {
                    MoveTo(State.SkippableFrameHeader, SkippableFrameHeaderLength);
                }
                else if (magic is ZstdDecoder.FrameMagic)
                {
                    MoveTo(State.FrameHeaderDescriptor, MagicLength + 1);
                }
                else
                {
                    throw ZstdDecoder.Corrupt("a frame does not start with the Zstandard magic number.");
                }

                break;

            case State.SkippableFrameHeader:
                _skippableLength = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[MagicLength..]);
                _position += data.Length;
                MoveTo(State.SkippableFrameContent, needed: 1);
                break;

            case State.FrameHeaderDescriptor:
                MoveTo(State.FrameHeader, MagicLength + ZstdDecoder.GetFrameHeaderLength(data.Span[MagicLength]));
                break;

            case State.FrameHeader:
                _header = ZstdDecoder.ReadFrameHeader(data.Span[MagicLength..]);
                CheckWindow();
                _decoder.BeginFrame(_header, data);
                _position += data.Length;
                MoveTo(State.BlockHeader, ZstdDecoder.BlockHeaderLength);
                break;

            case State.BlockHeader:
                _blockHeader = ZstdDecoder.ReadBlockHeader(data.Span);
                MoveTo(State.Block, ZstdDecoder.BlockHeaderLength + ZstdDecoder.GetBlockContentLength(_blockHeader, _header.BlockMaximumSize));
                break;

            case State.Block:
                _decoder.DecodeBlock(_blockHeader, data);
                _position += data.Length;
                if (!ZstdDecoder.IsLastBlock(_blockHeader))
                {
                    MoveTo(State.BlockHeader, ZstdDecoder.BlockHeaderLength);
                }
                else if (_header.HasChecksum)
                {
                    MoveTo(State.Checksum, ChecksumLength);
                }
                else
                {
                    MoveTo(State.FrameStart, MagicLength);
                }

                break;

            case State.Checksum:
                _decoder.VerifyChecksum(data);
                _position += data.Length;
                MoveTo(State.FrameStart, MagicLength);
                break;

            default:
                throw new InvalidOperationException("Unexpected state.");
        }
    }

    private void MoveTo(State state, int needed)
    {
        _state = state;
        _needed = needed;
    }

    private void CheckWindow()
    {
        // The content of a frame is not longer than its size, when it is known: a match cannot go before its start
        var window = Math.Min(_header.WindowSize, _header.ContentSize ?? ulong.MaxValue);
        if (window > (ulong)Math.Max(0, _maxMemoryUsage))
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The Zstandard data need a window of {window} bytes, more than the memory limit ({_maxMemoryUsage} bytes)."));
    }

    /// <summary>Makes room in the buffer for the data that are needed.</summary>
    private void PrepareBuffer()
    {
        var available = Available;
        var buffer = _buffer;
        if (buffer.Length < _needed || buffer.Length is 0)
        {
            buffer = new byte[Math.Max(MinBufferLength, (int)BitOperations.RoundUpToPowerOf2((uint)_needed))];
        }

        _buffer.AsSpan(_position, available).CopyTo(buffer);
        _buffer = buffer;
        _position = 0;
        _end = available;
    }

    private void OnRead(int count)
    {
        if (count > 0)
        {
            _end += count;
            _hasReadData = true;
            return;
        }

        // The data end between two frames. An empty input is not valid, as for the zstd tool
        if (_state is not State.FrameStart || Available > 0 || !_hasReadData)
            throw ZstdDecoder.Corrupt("the data are truncated.");

        _state = State.Ended;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _decoder.Dispose();
            if (!_leaveOpen)
            {
                _stream.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
