using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>
/// Reads the bits of the compressed data of a RAR entry, most significant bit first. The bits are kept in a 64-bit
/// container that is refilled 8 bytes at a time. After the end of the stream, the reader returns zeros for at most 8
/// bytes, so the decoders can peek past the end, and then throws an <see cref="InvalidDataException"/>.
/// <para>
/// The methods that read bits never read the stream: <see cref="Fill"/> or <see cref="FillAsync"/> does, between the
/// steps of a decoder. A decoder checks <see cref="NeedsInput"/> before each step, and a step (a symbol and its extra
/// bits, the Huffman tables, ...) consumes less than <see cref="Reserve"/> bytes.
/// </para>
/// </summary>
internal sealed class RarBitReader
{
    private const int BufferSize = 64 * 1024;
    private const int Padding = 16;

    /// <summary>
    /// The number of bytes that are buffered before a step, unless the stream ends before. The longest steps are the
    /// Huffman tables of RAR 2.0 (1028 lengths of at most 15 bits) and a PPMd match (6 symbols, each one with at most 64
    /// escapes that read a few bytes).
    /// </summary>
    private const int Reserve = 4096;

    private readonly byte[] _buffer = new byte[BufferSize + Padding];
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The reader does not own the stream")]
    private Stream _stream = Stream.Null;
    private int _length;
    private int _position;
    private long _bufferOffset;
    private bool _endOfStream;
    private ulong _bits;
    private int _count;

    // The position from which a decoder must stop to get more input or, at the end of the stream, from which every bit may be read
    private int _checkPosition = -1;

    public void Reset(Stream stream)
    {
        _stream = stream;
        _checkPosition = -1;
        _length = 0;
        _position = 0;
        _bufferOffset = 0;
        _endOfStream = false;
        _bits = 0;
        _count = 0;
    }

    /// <summary>Gets the number of bits read since <see cref="Reset"/>.</summary>
    public long BitPosition => ((_bufferOffset + _position) << 3) - _count;

    /// <summary>Gets a value indicating whether a decoder must check <see cref="NeedsInput"/> and <see cref="IsEndOfStream"/> before its next step: both are <see langword="false"/> otherwise.</summary>
    public bool MustCheck
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _position >= _checkPosition;
    }

    /// <summary>Gets the position, as <see cref="BitPosition"/>, from which <see cref="NeedsInput"/> is <see langword="true"/>.</summary>
    public long CheckBitPosition => _endOfStream ? long.MaxValue : (_bufferOffset + _checkPosition) << 3;

    /// <summary>Gets a value indicating whether the reader must be filled before the next step of the decoder.</summary>
    public bool NeedsInput => !_endOfStream && _position >= _checkPosition;

    /// <summary>Gets a value indicating whether every bit of the stream is read.</summary>
    public bool IsEndOfStream => _endOfStream && BitPosition >= (_bufferOffset + _length) << 3;

    /// <summary>Reads the stream until the input of a step is buffered, or until its end.</summary>
    public void Fill()
    {
        while (NeedsMoreInput())
        {
            SetRead(_stream.Read(_buffer, _length, BufferSize - _length));
        }
    }

    /// <summary>Reads the stream asynchronously until the input of a step is buffered, or until its end.</summary>
    public async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        while (NeedsMoreInput())
        {
            SetRead(await _stream.ReadAsync(_buffer.AsMemory(_length, BufferSize - _length), cancellationToken).ConfigureAwait(false));
        }
    }

    /// <summary>Gets a value indicating whether at least <paramref name="bytes"/> bytes remain, or the end of the stream is not reached yet.</summary>
    public bool HasBytes(int bytes) => !_endOfStream || ((_bufferOffset + _length) << 3) - BitPosition >= (long)bytes << 3;

    /// <summary>Returns the next 16 bits, left-aligned in the low 16 bits of the result, without consuming them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Peek16()
    {
        if (_count < 16)
        {
            Refill();
        }

        return (uint)(_bits >> 48);
    }

    /// <summary>Returns the next <paramref name="count"/> bits (1 to 32) without consuming them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Peek(int count)
    {
        if (_count < count)
        {
            Refill();
        }

        return (uint)(_bits >> (64 - count));
    }

    /// <summary>Consumes <paramref name="count"/> bits that a previous peek made available.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Skip(int count)
    {
        _bits <<= count;
        _count -= count;
    }

    /// <summary>Reads <paramref name="count"/> bits (0 to 32).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadBits(int count)
    {
        if (count is 0)
            return 0;

        var value = Peek(count);
        Skip(count);
        return value;
    }

    /// <summary>Reads <paramref name="count"/> bits (0 to 64).</summary>
    public ulong ReadBits64(int count)
    {
        if (count <= 32)
            return ReadBits(count);

        var high = (ulong)ReadBits(count - 32);
        return (high << 32) | ReadBits(32);
    }

    /// <summary>Skips the bits up to the next byte boundary.</summary>
    public void AlignToByte()
    {
        if (_count < 8)
        {
            Refill();
        }

        Skip(_count & 7);
    }

    /// <summary>Reads a byte at the current bit position, or returns -1 when every byte of the stream is read.</summary>
    public int ReadByteOrEnd()
    {
        if (_endOfStream && BitPosition + 8 > (_bufferOffset + _length) << 3)
            return -1;

        return (int)ReadBits(8);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Refill()
    {
        if (_position > _length - 8)
        {
            CheckPosition();
        }

        var value = BinaryPrimitives.ReadUInt64BigEndian(_buffer.AsSpan(_position, 8));
        _bits |= value >> _count;
        var bytes = (63 - _count) >> 3;
        _position += bytes;
        _count += bytes << 3;
    }

    private void CheckPosition()
    {
        if (!_endOfStream)
            throw new InvalidOperationException("The decoder reads more than the buffered input.");

        if (_position > _length + 8)
            throw new InvalidDataException("Unexpected end of the compressed data.");
    }

    /// <summary>Returns whether the stream must be read, after it moves the remaining bytes to the start of the buffer.</summary>
    private bool NeedsMoreInput()
    {
        // Twice what a step needs, so that a stream that returns a few bytes at a time does not move the bytes at each read
        if (_endOfStream || _length - _position >= Reserve * 2)
            return false;

        if (_position > 0)
        {
            _buffer.AsSpan(_position, _length - _position).CopyTo(_buffer);
            _bufferOffset += _position;
            _length -= _position;
            _position = 0;
            _checkPosition = _length - Reserve;
        }

        return true;
    }

    private void SetRead(int read)
    {
        if (read is 0)
        {
            _endOfStream = true;
            _buffer.AsSpan(_length, Padding).Clear();
            _checkPosition = _length;
            return;
        }

        _length += read;
        _checkPosition = _length - Reserve;
    }
}
