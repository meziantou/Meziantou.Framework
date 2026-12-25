// A port of the BCJ2 decoder of the LZMA SDK (Bcj2Dec.c of 7-Zip 9.20) by Igor Pavlov, which is in the public domain.
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.Intrinsics;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression.Internals.Filters;

/// <summary>
/// Decodes the BCJ2 filter of 7z (coder 0303011B): the x86 code without the addresses of its calls and jumps (the main
/// stream), the absolute addresses of the converted calls (the call stream) and jumps (the jump stream), both big-endian,
/// and the range-coded bits that tell which E8/E9/Jcc instructions were converted.
/// </summary>
internal sealed class Bcj2DecoderStream : ReadOnlyStreamBase
{
    private const uint TopValue = 1u << 24;
    private const int NumBitModelTotalBits = 11;
    private const uint BitModelTotal = 1u << NumBitModelTotalBits;
    private const int NumMoveBits = 5;

    private readonly LzmaInputBuffer _main;
    private readonly LzmaInputBuffer _call;
    private readonly LzmaInputBuffer _jump;
    private readonly LzmaInputBuffer _rangeCoder;
    private readonly long _outputLength;
    private readonly ushort[] _probs = new ushort[256 + 2];
    private readonly byte[] _pending = new byte[4];
    private int _pendingIndex;
    private int _pendingCount;
    private long _outputPosition;
    private byte _previousByte;
    private bool _needBit;
    private bool _needAddress;
    private LzmaInputBuffer? _inputToFill;
    private int _probIndex;
    private byte _jumpByte;
    private uint _range;
    private uint _code;
    private bool _initialized;
    private bool _finished;
    private bool _disposed;

    /// <param name="main">The main stream.</param>
    /// <param name="call">The stream of the addresses of the calls (E8).</param>
    /// <param name="jump">The stream of the addresses of the jumps (E9 and Jcc).</param>
    /// <param name="rangeCoder">The range-coded stream.</param>
    /// <param name="outputLength">The length of the decoded data, or -1 to decode until the end of the main stream.</param>
    /// <param name="leaveOpen">Whether to leave the four streams open when the stream is disposed.</param>
    public Bcj2DecoderStream(Stream main, Stream call, Stream jump, Stream rangeCoder, long outputLength, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(jump);
        ArgumentNullException.ThrowIfNull(rangeCoder);

        _main = new LzmaInputBuffer(main, leaveOpen);
        _call = new LzmaInputBuffer(call, leaveOpen, capacity: 1 << 12);
        _jump = new LzmaInputBuffer(jump, leaveOpen, capacity: 1 << 12);
        _rangeCoder = new LzmaInputBuffer(rangeCoder, leaveOpen, capacity: 1 << 12);
        _outputLength = outputLength;
        _probs.AsSpan().Fill((ushort)(BitModelTotal >> 1));
    }

    public override long Length => _outputLength >= 0 ? _outputLength : throw new NotSupportedException();

    protected override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (true)
        {
            var read = Decode(buffer);
            if (read > 0 || _inputToFill is null)
                return read;

            _inputToFill.Fill();
        }
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        while (true)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var read = Decode(buffer.Span);
            if (read > 0 || _inputToFill is null)
                return read;

            await _inputToFill.FillAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Decodes the next bytes from the buffered data of the four streams. When it needs more data of one of them, it sets
    /// <see cref="_inputToFill"/> and returns the bytes it decoded before.
    /// </summary>
    private int Decode(Span<byte> buffer)
    {
        _inputToFill = null;
        var main = _main;
        var outputLength = _outputLength;
        var written = 0;
        while (written < buffer.Length && !_finished)
        {
            if (outputLength >= 0 && _outputPosition == outputLength)
            {
                _finished = true;
                break;
            }

            // The bytes of a converted address that did not fit in the previous read
            if (_pendingCount > 0)
            {
                var pendingCount = Math.Min(_pendingCount, buffer.Length - written);
                if (outputLength >= 0)
                {
                    pendingCount = (int)Math.Min(pendingCount, outputLength - _outputPosition);
                }

                _pending.AsSpan(_pendingIndex, pendingCount).CopyTo(buffer[written..]);
                _pendingIndex += pendingCount;
                _pendingCount -= pendingCount;
                written += pendingCount;
                _outputPosition += pendingCount;
                continue;
            }

            // An instruction that ended the previous read
            if (_needBit || _needAddress)
            {
                DecodeInstruction(_jumpByte, _probIndex, buffer, ref written);
                if (_inputToFill is not null)
                    break;

                continue;
            }

            if (!main.IsBuffered(1))
            {
                _inputToFill = main;
                break;
            }

            if (main.Available == 0)
            {
                if (outputLength >= 0)
                    throw new InvalidDataException("The BCJ2 data is corrupt: the main stream is too short.");

                _finished = true;
                break;
            }

            // Copy the buffered bytes of the main stream, and decode the E8, E9 and Jcc instructions they contain
            var input = main.Buffer;
            while (true)
            {
                var position = main.Position;
                var limit = Math.Min(main.End - position, buffer.Length - written);
                if (outputLength >= 0)
                {
                    limit = (int)Math.Min(limit, outputLength - _outputPosition);
                }

                if (limit <= 0)
                    break;

                var chunk = input.AsSpan(position, limit);
                var previous = _previousByte;
                var index = IsJcc(previous, chunk[0]) ? 0 : IndexOfInstruction(chunk);
                if (index < 0)
                {
                    chunk.CopyTo(buffer[written..]);
                    _previousByte = chunk[^1];
                    main.Position = position + limit;
                    written += limit;
                    _outputPosition += limit;
                    break;
                }

                var count = index + 1;
                chunk[..count].CopyTo(buffer[written..]);
                if (index > 0)
                {
                    previous = chunk[index - 1];
                }

                _previousByte = previous;
                main.Position = position + count;
                written += count;
                _outputPosition += count;

                // No bit is coded for an instruction on the last byte of the output
                if (outputLength >= 0 && _outputPosition == outputLength)
                    break;

                var b = chunk[index];
                var probIndex = b == 0xE8 ? previous : b == 0xE9 ? 256 : 257;
                if (written == buffer.Length)
                {
                    // Decode the instruction in the next read, so the data of this read is returned before any error
                    _needBit = true;
                    _jumpByte = b;
                    _probIndex = probIndex;
                    break;
                }

                if (!DecodeInstruction(b, probIndex, buffer, ref written))
                    break;
            }

            if (_inputToFill is not null)
                break;
        }

        return written;
    }

    /// <summary>
    /// Decodes whether the E8, E9 or Jcc instruction <paramref name="b"/> was converted, and writes the relative address of a
    /// converted instruction to <paramref name="buffer"/>, or to the pending bytes when it does not fit.
    /// </summary>
    /// <returns><see langword="false"/> when the address does not fit in <paramref name="buffer"/>, or when the next call must decode the instruction because a stream must be filled first.</returns>
    private bool DecodeInstruction(byte b, int probIndex, Span<byte> buffer, ref int written)
    {
        if (!_needAddress)
        {
            // A bit reads 1 byte at most, after the 5 bytes that initialize the range decoder
            if (!_rangeCoder.IsBuffered(_initialized ? 1 : 6))
            {
                _inputToFill = _rangeCoder;
                _needBit = true;
                _jumpByte = b;
                _probIndex = probIndex;
                return false;
            }

            _needBit = false;
            if (DecodeBit(probIndex) == 0)
            {
                _previousByte = b;
                return true;
            }
        }

        var source = b == 0xE8 ? _call : _jump;
        if (!source.IsBuffered(4))
        {
            _inputToFill = source;
            _needAddress = true;
            _jumpByte = b;
            return false;
        }

        _needAddress = false;
        var address = BinaryPrimitives.ReadUInt32BigEndian(source.ReadExactly(4));
        var dest = address - (uint)(_outputPosition + 4);
        _previousByte = (byte)(dest >> 24);
        var room = buffer.Length - written;
        if (_outputLength >= 0)
        {
            room = (int)Math.Min(room, _outputLength - _outputPosition);
        }

        if (room >= 4)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer[written..], dest);
            written += 4;
            _outputPosition += 4;
            return true;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(_pending, dest);
        _pendingIndex = 0;
        _pendingCount = 4;
        return false;
    }

    /// <summary>
    /// Returns the index of the first E8 or E9 byte of <paramref name="data"/>, or of the second byte of its first Jcc
    /// instruction (0F 80 to 0F 8F), or -1 when there is none. A Jcc whose 0F byte is before <paramref name="data"/> is ignored.
    /// </summary>
    internal static int IndexOfInstruction(ReadOnlySpan<byte> data)
    {
        if (IsCallOrJump(data[0]))
            return 0;

        // Compare each byte and the byte before it, a vector at a time. The last vector overlaps the previous one: the bytes
        // it scans again have no match.
        if (Vector256.IsHardwareAccelerated && data.Length > Vector256<byte>.Count)
        {
            var last = data.Length - Vector256<byte>.Count;
            for (var i = 1; ; i += Vector256<byte>.Count)
            {
                i = Math.Min(i, last);
                var current = Vector256.Create(data.Slice(i, Vector256<byte>.Count));
                var previous = Vector256.Create(data.Slice(i - 1, Vector256<byte>.Count));
                var matches = Vector256.Equals(current & Vector256.Create((byte)0xFE), Vector256.Create((byte)0xE8))
                    | (Vector256.Equals(previous, Vector256.Create((byte)0x0F)) & Vector256.Equals(current & Vector256.Create((byte)0xF0), Vector256.Create((byte)0x80)));
                if (matches != Vector256<byte>.Zero)
                    return i + BitOperations.TrailingZeroCount(matches.ExtractMostSignificantBits());

                if (i == last)
                    return -1;
            }
        }

        if (Vector128.IsHardwareAccelerated && data.Length > Vector128<byte>.Count)
        {
            var last = data.Length - Vector128<byte>.Count;
            for (var i = 1; ; i += Vector128<byte>.Count)
            {
                i = Math.Min(i, last);
                var current = Vector128.Create(data.Slice(i, Vector128<byte>.Count));
                var previous = Vector128.Create(data.Slice(i - 1, Vector128<byte>.Count));
                var matches = Vector128.Equals(current & Vector128.Create((byte)0xFE), Vector128.Create((byte)0xE8))
                    | (Vector128.Equals(previous, Vector128.Create((byte)0x0F)) & Vector128.Equals(current & Vector128.Create((byte)0xF0), Vector128.Create((byte)0x80)));
                if (matches != Vector128<byte>.Zero)
                    return i + BitOperations.TrailingZeroCount(matches.ExtractMostSignificantBits());

                if (i == last)
                    return -1;
            }
        }

        for (var i = 1; i < data.Length; i++)
        {
            if (IsCallOrJump(data[i]) || IsJcc(data[i - 1], data[i]))
                return i;
        }

        return -1;
    }

    private static bool IsCallOrJump(byte b) => (b & 0xFE) == 0xE8;

    internal static bool IsJcc(byte previous, byte b) => previous == 0x0F && (b & 0xF0) == 0x80;

    private uint DecodeBit(int index)
    {
        if (!_initialized)
        {
            _initialized = true;
            for (var i = 0; i < 5; i++)
            {
                _code = (_code << 8) | _rangeCoder.ReadByteOrThrow();
            }

            _range = uint.MaxValue;
        }

        uint prob = _probs[index];
        var bound = (_range >> NumBitModelTotalBits) * prob;
        uint bit;
        if (_code < bound)
        {
            _range = bound;
            _probs[index] = (ushort)(prob + ((BitModelTotal - prob) >> NumMoveBits));
            bit = 0;
        }
        else
        {
            _range -= bound;
            _code -= bound;
            _probs[index] = (ushort)(prob - (prob >> NumMoveBits));
            bit = 1;
        }

        if (_range < TopValue)
        {
            _range <<= 8;
            _code = (_code << 8) | _rangeCoder.ReadByteOrThrow();
        }

        return bit;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _main.Dispose();
            _call.Dispose();
            _jump.Dispose();
            _rangeCoder.Dispose();
        }

        base.Dispose(disposing);
    }
}
