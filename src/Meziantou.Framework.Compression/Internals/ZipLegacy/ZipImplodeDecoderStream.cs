using Meziantou.Framework.Compression.Internals.Deflate64;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.ZipLegacy;

/// <summary>
/// Decodes the implode method of zip (method 6, PKWARE APPNOTE section 5.3): a sliding window of 4 or 8 KiB and 2 or 3
/// Shannon-Fano trees. The data start with the trees (the literal tree when there is one, the length tree and the distance
/// tree), each written as runs of bit lengths. Then each item starts with a bit: 1 for a literal (8 bits, or a code of the
/// literal tree), 0 for a copy: the low bits of the distance (6 or 7), its high bits from the distance tree, and the length
/// from the length tree (the code 63 is followed by 8 more bits), plus 2, or 3 with a literal tree.
/// </summary>
/// <remarks>
/// <para>
/// The trees are canonical Huffman codes (the codes of each length follow those of the shorter lengths, in the order of the
/// values) whose bits are complemented. The bytes before the start of the data read as zeros, as Info-ZIP does.
/// </para>
/// <para>
/// PKZIP 1.01 and 1.02 add 3 to the length with a window of 8 KiB, and 2 with a window of 4 KiB, whatever the number of trees
/// (https://www.hanshq.net/zip2.html). No field of the archive tells it, but the data decode to another length with the wrong
/// rule. When both rules differ, the data are read first and measured: the rule of the specification is used, unless only
/// the other one gives the length of the content.
/// </para>
/// </remarks>
internal sealed class ZipImplodeDecoderStream : ReadOnlyStreamBase
{
    private const int WindowSize = 1 << 13;

    // The bytes that a step needs in the buffer of the reader: the trees (3 times 257 bytes), or an item (at most 55 bits),
    // and the 64 bits the reader keeps in advance
    private const int TreesInput = (3 * 257) + 8;
    private const int ItemInput = 16;

    // The archives of PKZIP 1.01 and 1.02 are from 1989, and were stored on floppy disks: longer data are not measured
    private const int MaxMeasuredLength = 16 * 1024 * 1024;

    private readonly Stream _input;
    private readonly bool _leaveOpen;
    private readonly long _outputLength;
    private readonly bool _largeWindow;
    private readonly bool _literalTree;
    private readonly int _distanceLowBits;
    private readonly LsbHuffmanDecoder _literalCode = new(256);
    private readonly LsbHuffmanDecoder _lengthCode = new(64);
    private readonly LsbHuffmanDecoder _distanceCode = new(64);
    private readonly byte[] _window = new byte[WindowSize];

    // The data read to be measured
    private byte[] _measured = [];
    private int _measuredLength;

    private LsbBitReader? _reader;
    private int _minimumLength;
    private long _position;
    private long _remaining;
    private bool _treesRead;
    private int _copyRemaining;
    private int _copyDistance;
    private bool _disposed;

    public ZipImplodeDecoderStream(Stream input, bool largeWindow, bool literalTree, long outputLength, bool leaveOpen)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(outputLength);
        _input = input;
        _leaveOpen = leaveOpen;
        _outputLength = outputLength;
        _remaining = outputLength;
        _largeWindow = largeWindow;
        _literalTree = literalTree;
        _distanceLowBits = largeWindow ? 7 : 6;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_remaining is 0 || buffer.IsEmpty)
            return 0;

        if (_reader is null)
        {
            while (NeedsMeasuredData)
            {
                var read = _input.Read(GetMeasuredFreeSpace().Span);
                if (read is 0)
                    break;

                _measuredLength += read;
            }

            _reader = CreateReader();
        }

        return Decode(_reader, buffer, asynchronous: false);
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_remaining is 0 || buffer.IsEmpty)
            return 0;

        if (_reader is null)
        {
            while (NeedsMeasuredData)
            {
                var read = await _input.ReadAsync(GetMeasuredFreeSpace(), cancellationToken).ConfigureAwait(false);
                if (read is 0)
                    break;

                _measuredLength += read;
            }

            _reader = CreateReader();
        }

        while (true)
        {
            var read = Decode(_reader, buffer.Span, asynchronous: true);
            if (read > 0)
                return read;

            await _reader.FillAsync(_treesRead ? ItemInput : TreesInput, cancellationToken).ConfigureAwait(false);
        }
    }

    // The minimum length of a copy
    private int StandardMinimumLength => _literalTree ? 3 : 2;

    private int OldMinimumLength => _largeWindow ? 3 : 2;

    private bool NeedsMeasuredData => StandardMinimumLength != OldMinimumLength && _measuredLength < MaxMeasuredLength;

    private Memory<byte> GetMeasuredFreeSpace()
    {
        if (_measuredLength == _measured.Length)
        {
            Array.Resize(ref _measured, Math.Clamp(_measured.Length * 2, 16 * 1024, MaxMeasuredLength));
        }

        return _measured.AsMemory(_measuredLength);
    }

    private LsbBitReader CreateReader()
    {
        _minimumLength = StandardMinimumLength;
        var input = _input;
        if (_measuredLength > 0)
        {
            if (_measuredLength < MaxMeasuredLength && !HasOutputLength(StandardMinimumLength) && HasOutputLength(OldMinimumLength))
            {
                _minimumLength = OldMinimumLength;
            }

            input = new PrefixedStream(_measured, _measuredLength, _input, leaveOpen: true);
            _measured = [];
        }

        return new LsbBitReader(input, 4096);
    }

    /// <summary>Gets a value indicating whether the measured data decode to the length of the content, and end there, with a minimum length of the copies.</summary>
    private bool HasOutputLength(int minimumLength)
    {
        var reader = new LsbBitReader(new MemoryStream(_measured, 0, _measuredLength, writable: false), 4096);
        try
        {
            ReadTrees(reader);
            var length = 0L;
            while (length < _outputLength)
            {
                if (ReadItem(reader, out _, out _, out var copyLength))
                {
                    length++;
                }
                else
                {
                    length += copyLength + minimumLength;
                }
            }

            return length == _outputLength && !reader.TryRead(8, out _);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>Reads the next bytes. An <paramref name="asynchronous"/> read stops when the decoder needs input that is not in the buffer of the reader.</summary>
    private int Decode(LsbBitReader reader, Span<byte> buffer, bool asynchronous)
    {
        if (!_treesRead)
        {
            if (asynchronous && !reader.HasInput(TreesInput))
                return 0;

            ReadTrees(reader);
            _treesRead = true;
        }

        var written = 0;
        while (written < buffer.Length && _remaining > 0)
        {
            if (_copyRemaining > 0)
            {
                var value = _position >= _copyDistance ? _window[(int)(_position - _copyDistance) & (WindowSize - 1)] : (byte)0;
                _copyRemaining--;
                buffer[written++] = Output(value);
                continue;
            }

            if (asynchronous && !reader.HasInput(ItemInput))
                break;

            if (ReadItem(reader, out var literal, out _copyDistance, out var copyLength))
            {
                buffer[written++] = Output(literal);
            }
            else
            {
                _copyRemaining = copyLength + _minimumLength;
            }
        }

        return written;
    }

    /// <summary>Reads an item: a literal, or a copy, whose length does not have the minimum length.</summary>
    /// <returns><see langword="true"/> for a literal; <see langword="false"/> for a copy.</returns>
    private bool ReadItem(LsbBitReader reader, out byte literal, out int copyDistance, out int copyLength)
    {
        literal = 0;
        copyDistance = 0;
        copyLength = 0;
        if (reader.Read(1) is not 0)
        {
            literal = (byte)(_literalTree ? _literalCode.Decode(reader) : (int)reader.Read(8));
            return true;
        }

        var low = (int)reader.Read(_distanceLowBits);
        var high = _distanceCode.Decode(reader);
        copyDistance = ((high << _distanceLowBits) | low) + 1;
        copyLength = _lengthCode.Decode(reader);
        if (copyLength is 63)
        {
            copyLength += (int)reader.Read(8);
        }

        return false;
    }

    private byte Output(byte value)
    {
        _window[(int)_position & (WindowSize - 1)] = value;
        _position++;
        _remaining--;
        return value;
    }

    private void ReadTrees(LsbBitReader reader)
    {
        Span<byte> lengths = stackalloc byte[256];
        if (_literalTree)
        {
            ReadTree(reader, lengths);
            _literalCode.Build(lengths, inverted: true);
        }

        ReadTree(reader, lengths[..64]);
        _lengthCode.Build(lengths[..64], inverted: true);
        ReadTree(reader, lengths[..64]);
        _distanceCode.Build(lengths[..64], inverted: true);
    }

    /// <summary>Reads the bit lengths of a tree: a byte with the number of bytes minus 1, then bytes with a count minus 1 (high 4 bits) and a bit length minus 1 (low 4 bits).</summary>
    private static void ReadTree(LsbBitReader reader, Span<byte> lengths)
    {
        var byteCount = (int)reader.Read(8) + 1;
        var index = 0;
        for (var i = 0; i < byteCount; i++)
        {
            var value = (int)reader.Read(8);
            var length = (value & 0x0F) + 1;
            var count = (value >> 4) + 1;
            if (index + count > lengths.Length)
                throw new InvalidDataException("The imploded data have a tree with too many values.");

            lengths.Slice(index, count).Fill((byte)length);
            index += count;
        }

        if (index != lengths.Length)
            throw new InvalidDataException("The imploded data have a tree with too few values.");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed && !_leaveOpen)
        {
            _input.Dispose();
        }

        _disposed = true;
        base.Dispose(disposing);
    }
}
