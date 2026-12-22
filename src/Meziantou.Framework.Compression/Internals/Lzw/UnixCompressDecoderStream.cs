using System.Runtime.ExceptionServices;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Lzw;

/// <summary>
/// Decodes the LZW data of the Unix compress command (.Z): the header <c>1F 9D</c>, a byte with the maximum width of the
/// codes (9 to 16 bits) and the block mode flag, and the codes, least significant bit first, from 9 bits wide.
/// </summary>
/// <remarks>
/// <para>
/// compress writes the codes in groups of 8 codes (as many bytes as the width of the codes), and pads the last group when
/// the width of the codes changes or when the table is cleared (the code 256 of the block mode): the decoder skips the rest
/// of the group, as ncompress and 7-Zip do. The width grows when the next free code no longer fits.
/// </para>
/// <para>
/// When the maximum width is 9 bits, the codes grow to 10 bits when the table is full, as in gzip, 7-Zip, and ncompress up to
/// 5.0. The codes of ncompress 5.1 and later stay at 9 bits: these data are not decoded, because the header does not tell them
/// from the ones of ncompress 4.2.4 to 5.0, which are damaged, and which would give wrong data without an error.
/// </para>
/// </remarks>
internal sealed class UnixCompressDecoderStream : ResumableDecoderStream
{
    private const int InputBufferSize = 16 * 1024;
    private const int HeaderLength = 3;
    private const int MinBits = 9;
    private const int MaxBits = 16;
    private const int ClearCode = 256;
    private const int CodesPerGroup = 8;

    // The bits not read yet are the _bitCount lowest bits of _bitBuffer
    private ulong _bitBuffer;
    private int _bitCount;

    // The number of codes read in the current group, and the number of bits to skip before the next code
    private int _groupCodes;
    private int _skipBits;

    private readonly ushort[] _prefixes = new ushort[1 << MaxBits];
    private readonly byte[] _suffixes = new byte[1 << MaxBits];
    private readonly byte[] _stack = new byte[(1 << MaxBits) + 1];
    private int _stackTop;

    private bool _headerRead;
    private bool _ended;
    private ExceptionDispatchInfo? _error;
    private int _maxBits;
    private bool _blockMode;
    private int _maxMaxCode;
    private int _bits;
    private int _maxCode;
    private int _freeCode;
    private int _oldCode = -1;
    private byte _finalByte;

    public UnixCompressDecoderStream(Stream input, bool leaveOpen)
        : base(input, InputBufferSize, leaveOpen)
    {
        _stackTop = _stack.Length;
    }

    protected override bool TryDecode(Span<byte> buffer, out int written)
    {
        written = 0;
        _error?.Throw();
        try
        {
            if (!_headerRead && !TryReadHeader())
                return false;

            while (written < buffer.Length)
            {
                if (_stackTop < _stack.Length)
                {
                    var count = Math.Min(_stack.Length - _stackTop, buffer.Length - written);
                    _stack.AsSpan(_stackTop, count).CopyTo(buffer[written..]);
                    _stackTop += count;
                    written += count;
                    continue;
                }

                if (_ended)
                    return true;

                if (!TryDecodeCode())
                    return written > 0;
            }
        }
        catch (InvalidDataException ex) when (written > 0)
        {
            // Return the data that precede the error first
            _error = ExceptionDispatchInfo.Capture(ex);
        }

        return true;
    }

    private bool TryReadHeader()
    {
        var header = Input.Buffer.AsSpan(Input.Position, Input.End - Input.Position);
        ReadOnlySpan<byte> magic = [0x1F, 0x9D];
        if (!(header.Length < magic.Length ? magic.StartsWith(header) : header.StartsWith(magic)))
            throw new InvalidDataException("The data do not start with the header of the compress format.");

        if (header.Length < HeaderLength)
        {
            if (Input.IsEndOfStream)
                throw new InvalidDataException("The header of the compress data is truncated.");

            return false;
        }

        var flags = header[2];
        _maxBits = flags & 0x1F;
        if (_maxBits is < MinBits or > MaxBits)
            throw new InvalidDataException($"The compress data use codes of {_maxBits} bits, but the maximum is {MaxBits}.");

        Input.Position += HeaderLength;
        _headerRead = true;
        _blockMode = (flags & 0x80) is not 0;
        _maxMaxCode = 1 << _maxBits;
        _freeCode = _blockMode ? ClearCode + 1 : ClearCode;
        SetBits(MinBits);
        return true;
    }

    private void SetBits(int bits)
    {
        // The rest of the group is padding
        if (_groupCodes > 0)
        {
            _skipBits += (CodesPerGroup - _groupCodes) * _bits;
            _groupCodes = 0;
        }

        // The maximum is checked only when the width grows: with a maximum of 9 bits, the codes grow to 10 bits
        _bits = bits;
        _maxCode = bits > MinBits && bits == _maxBits ? _maxMaxCode : (1 << bits) - 1;
    }

    /// <summary>Decodes the next code: its string is on the stack, unless the data end.</summary>
    /// <returns><see langword="false"/> when more input is needed.</returns>
    private bool TryDecodeCode()
    {
        while (true)
        {
            if (_freeCode > _maxCode)
            {
                SetBits(_bits + 1);
            }

            if (!TryReadCode(out var code))
                return false;

            if (_ended)
                return true;

            if (_oldCode < 0)
            {
                if (code >= 256)
                    throw new InvalidDataException("The compress data start with an invalid code.");

                _finalByte = (byte)code;
                _oldCode = code;
                _stack[--_stackTop] = (byte)code;
                return true;
            }

            if (code is ClearCode && _blockMode)
            {
                // The next code adds an unused entry at 256: the free codes start at 257 again
                _freeCode = ClearCode;
                SetBits(MinBits);
                continue;
            }

            var top = _stack.Length;
            var current = code;
            if (current >= _freeCode)
            {
                if (current > _freeCode)
                    throw new InvalidDataException("The compress data contain an undefined code.");

                _stack[--top] = _finalByte;
                current = _oldCode;
            }

            while (current >= 256)
            {
                if (top <= 1)
                    throw new InvalidDataException("The compress data contain an invalid code.");

                _stack[--top] = _suffixes[current];
                current = _prefixes[current];
            }

            _finalByte = (byte)current;
            _stack[--top] = _finalByte;
            if (_freeCode < _maxMaxCode)
            {
                _prefixes[_freeCode] = (ushort)_oldCode;
                _suffixes[_freeCode] = _finalByte;
                _freeCode++;
            }

            _oldCode = code;
            _stackTop = top;
            return true;
        }
    }

    /// <summary>Reads a code, or finds the end of the data: a code that is not complete is padding.</summary>
    /// <returns><see langword="false"/> when more input is needed.</returns>
    private bool TryReadCode(out int code)
    {
        var bits = _bits;
        while (_skipBits > 0 || _bitCount < bits)
        {
            if (_skipBits > 0 && _bitCount > 0)
            {
                var skipped = Math.Min(_skipBits, _bitCount);
                _bitBuffer >>= skipped;
                _bitCount -= skipped;
                _skipBits -= skipped;
                continue;
            }

            if (Input.Position == Input.End)
            {
                code = 0;
                _ended = Input.IsEndOfStream;
                return _ended;
            }

            var input = Input.Buffer.AsSpan(Input.Position, Input.End - Input.Position);
            var count = Math.Min(input.Length, (63 - _bitCount) >> 3);
            for (var i = 0; i < count; i++)
            {
                _bitBuffer |= (ulong)input[i] << _bitCount;
                _bitCount += 8;
            }

            Input.Position += count;
        }

        code = (int)(_bitBuffer & ((1UL << bits) - 1));
        _bitBuffer >>= bits;
        _bitCount -= bits;
        _groupCodes = (_groupCodes + 1) & (CodesPerGroup - 1);
        return true;
    }
}
