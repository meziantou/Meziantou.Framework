using System.Buffers.Binary;

namespace Meziantou.Framework.Compression.Internals.Zstandard;

/// <summary>
/// Decodes the blocks with <see cref="ZstdDecoder"/>, into a buffer that keeps the end of the content of the frame: the
/// window, which the next matches may copy.
/// </summary>
internal sealed class ManagedZstandardFrameDecoder : ZstandardFrameDecoder
{
    private const int MinBufferLength = 64 * 1024;

    private readonly ZstdDecoder _decoder = new();
    private readonly System.IO.Hashing.XxHash64 _checksum = new();
    private readonly long _maxMemoryUsage;
    private ZstdDecoder.FrameHeader _header;
    private long _contentLength;

    // The content of the frame ends at _end, and the content from _position is not read yet
    private byte[] _buffer = [];
    private int _position;
    private int _end;

    public ManagedZstandardFrameDecoder(long maxMemoryUsage)
    {
        _maxMemoryUsage = maxMemoryUsage;
    }

    public override void BeginFrame(in ZstdDecoder.FrameHeader header, ReadOnlyMemory<byte> data)
    {
        _header = header;
        _decoder.BeginFrame();
        _checksum.Reset();
        _contentLength = 0;
        _position = 0;
        _end = 0;
    }

    public override void DecodeBlock(int blockHeader, ReadOnlyMemory<byte> data)
    {
        MakeRoom();
        _decoder.DecodeBlock(blockHeader, data.Span[ZstdDecoder.BlockHeaderLength..], _buffer, ref _end, frameStart: 0, _header);
        _contentLength += _end - _position;
        if (_header.ContentSize is { } contentSize && ((ulong)_contentLength > contentSize || (ZstdDecoder.IsLastBlock(blockHeader) && (ulong)_contentLength != contentSize)))
            throw ZstdDecoder.Corrupt("a frame does not produce the content size of its header.");

        if (_header.HasChecksum)
        {
            _checksum.Append(_buffer.AsSpan(_position, _end - _position));
        }
    }

    public override void VerifyChecksum(ReadOnlyMemory<byte> data)
    {
        if ((uint)_checksum.GetCurrentHashAsUInt64() != BinaryPrimitives.ReadUInt32LittleEndian(data.Span))
            throw ZstdDecoder.Corrupt("the content of a frame does not match its checksum.");
    }

    public override int Read(Span<byte> buffer)
    {
        var count = Math.Min(buffer.Length, _end - _position);
        _buffer.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    /// <summary>
    /// Makes room for a block after the window. The buffer grows with the content, so that a small frame that declares a
    /// large window uses little memory; once it has its maximum length, the window moves to its start.
    /// </summary>
    private void MakeRoom()
    {
        var contentSize = _header.ContentSize ?? long.MaxValue;
        var room = (int)Math.Min((ulong)_header.BlockMaximumSize, contentSize - (ulong)_contentLength) + ZstdDecoder.OutputSlack;
        if (_buffer.Length - _end >= room)
        {
            _position = _end;
            return;
        }

        // An array holds a bit less than 2 GiB: a larger window keeps the end of the content that fits in it
        var window = (int)Math.Min(Math.Min(_header.WindowSize, contentSize), (ulong)(Array.MaxLength - ZstdDecoder.MaxBlockSize - ZstdDecoder.OutputSlack));
        var kept = Math.Min(window, _end);
        var maximumLength = GetMaximumLength(window, room, contentSize);
        if (_buffer.Length < maximumLength)
        {
            var length = Math.Clamp(2L * _buffer.Length, Math.Min(maximumLength, Math.Max(MinBufferLength, (long)_end + room)), maximumLength);
            var buffer = new byte[(int)length];
            _buffer.AsSpan(_end - kept, kept).CopyTo(buffer);
            _buffer = buffer;
        }
        else
        {
            _buffer.AsSpan(_end - kept, kept).CopyTo(_buffer);
        }

        _end = kept;
        _position = kept;
    }

    /// <summary>
    /// Gets the maximum length of the buffer. The window moves each time the room after it is full: the room is as large as
    /// the window, or half of a large one, so that it does not move too often, within the memory limit.
    /// </summary>
    private int GetMaximumLength(int window, int room, ulong contentSize)
    {
        const int LargeWindow = 16 * 1024 * 1024;
        var preferredRoom = window <= LargeWindow ? Math.Max(window, 2 * ZstdDecoder.MaxBlockSize) : Math.Max(window / 2, LargeWindow);
        var length = window + Math.Max(room, Math.Min(preferredRoom, _maxMemoryUsage - window));
        return (int)Math.Min(Math.Min(length, Array.MaxLength), (long)Math.Min(contentSize, (ulong)Array.MaxLength) + ZstdDecoder.OutputSlack);
    }
}
