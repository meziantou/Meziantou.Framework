using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression.Internals.Filters;

/// <summary>
/// Encodes the BCJ2 filter of 7z, that <see cref="Bcj2DecoderStream"/> decodes: the addresses of the calls and of the jumps
/// of x86 code become absolute, and are written to their own streams. The four streams end when the encoder is disposed,
/// and stay open.
/// </summary>
[SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The caller owns the outputs")]
internal sealed class Bcj2EncoderStream : WriteOnlyStreamBase
{
    private const int NumBitModelTotalBits = 11;
    private const int BufferSize = 1 << 16;
    private const int AddressSize = sizeof(uint);

    /// <summary>The longest relative address that is converted: the 4 bytes after an instruction are rarely an address above.</summary>
    private const uint RelativeLimit = 1 << 26;

    private readonly Stream _main;
    private readonly Stream _call;
    private readonly Stream _jump;
    private readonly Stream _rangeCoded;
    private readonly LzmaRangeEncoder _rangeEncoder = new();
    private readonly ushort[] _probs = new ushort[256 + 2];

    /// <summary>The input that is not encoded yet: the last bytes wait for the address that may follow an instruction.</summary>
    private readonly byte[] _buffer = new byte[BufferSize];

    /// <summary>The bytes of the main stream to write.</summary>
    private readonly byte[] _mainBuffer = new byte[BufferSize];
    private int _bufferLength;

    /// <summary>The position in the input of the start of the buffer, modulo 2^32.</summary>
    private uint _bufferPosition;
    private byte _previousByte;
    private bool _disposed;

    /// <param name="main">Receives the code without the addresses converted.</param>
    /// <param name="call">Receives the addresses of the calls (E8).</param>
    /// <param name="jump">Receives the addresses of the jumps (E9 and Jcc).</param>
    /// <param name="rangeCoded">Receives the range-coded bits that tell which instructions are converted.</param>
    public Bcj2EncoderStream(Stream main, Stream call, Stream jump, Stream rangeCoded)
    {
        _main = main;
        _call = call;
        _jump = jump;
        _rangeCoded = rangeCoded;
        _probs.AsSpan().Fill(1 << (NumBitModelTotalBits - 1));
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (!buffer.IsEmpty)
        {
            var count = Math.Min(buffer.Length, BufferSize - _bufferLength);
            buffer[..count].CopyTo(_buffer.AsSpan(_bufferLength));
            _bufferLength += count;
            buffer = buffer[count..];
            if (_bufferLength == BufferSize)
            {
                Encode(finishing: false);
            }
        }
    }

    /// <summary>Encodes the buffer, but an instruction whose address is not complete, unless <paramref name="finishing"/>.</summary>
    private void Encode(bool finishing)
    {
        Span<byte> address = stackalloc byte[AddressSize];
        var data = _buffer.AsSpan(0, _bufferLength);
        var position = 0;
        var mainLength = 0;
        while (position < data.Length)
        {
            var remaining = data[position..];
            var index = Bcj2DecoderStream.IsJcc(_previousByte, remaining[0]) ? 0 : Bcj2DecoderStream.IndexOfInstruction(remaining);
            var isIncomplete = index >= 0 && remaining.Length - index - 1 < AddressSize;
            var copied = index < 0 ? remaining.Length
                : isIncomplete && !finishing ? index
                : index + 1;
            remaining[..copied].CopyTo(_mainBuffer.AsSpan(mainLength));
            mainLength += copied;
            position += copied;
            if (index < 0 || copied == index)
            {
                if (copied > 0)
                {
                    _previousByte = remaining[copied - 1];
                }

                break;
            }

            var instruction = remaining[index];
            var previous = index > 0 ? remaining[index - 1] : _previousByte;
            var probIndex = instruction switch
            {
                0xE8 => previous,
                0xE9 => 256,
                _ => 257,
            };

            if (!isIncomplete)
            {
                var relative = BinaryPrimitives.ReadUInt32LittleEndian(data[position..]);
                if (relative + RelativeLimit < 2 * RelativeLimit)
                {
                    _rangeEncoder.EncodeBit(_probs, probIndex, 1);
                    position += AddressSize;
                    BinaryPrimitives.WriteUInt32BigEndian(address, relative + _bufferPosition + (uint)position);
                    (instruction is 0xE8 ? _call : _jump).Write(address);
                    _previousByte = (byte)(relative >> 24);
                    continue;
                }
            }

            _rangeEncoder.EncodeBit(_probs, probIndex, 0);
            _previousByte = instruction;
        }

        _main.Write(_mainBuffer.AsSpan(0, mainLength));
        WriteRangeCoded();
        data[position..].CopyTo(_buffer);
        _bufferLength -= position;
        _bufferPosition += (uint)position;
    }

    private void WriteRangeCoded()
    {
        _rangeCoded.Write(_rangeEncoder.Buffer.AsSpan(0, _rangeEncoder.Length));
        _rangeEncoder.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            Encode(finishing: true);
            _rangeEncoder.Flush();
            WriteRangeCoded();
        }

        base.Dispose(disposing);
    }
}
