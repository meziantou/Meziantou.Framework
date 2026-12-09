using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Reads the samples of a stored line of a pixel-interleaved Cineon image (field 1.29, note 1) and writes the pixels of the
/// line in the source layout of the image.
/// </summary>
/// <remarks>
/// <para>
/// The fields (samples) of a line are packed into cells of 8, 16 or 32 bits stored in the byte order of the file, the first
/// field of a cell in its most significant bits when the cell is left-justified, the last one in its least significant bits
/// when it is right-justified. Without the high bit of the packing field, a pixel of several channels starts a new cell and
/// a cell holds the fields of one pixel; with it (or for one channel), the fields of consecutive pixels share the cells.
/// Every line starts on a new cell. 8 and 16-bit samples are a stream of bytes and of 16-bit words, as ImageMagick and
/// OpenImageIO read them, and the line ends on a cell boundary, unless the caller knows that they have the cells of the
/// packing (one pixel per cell).
/// </para>
/// <para>
/// Samples of up to 8 bits are scaled to 8-bit samples, deeper ones to 16-bit samples:
/// <c>(v × max' + max / 2) / max</c>. The channels of an RGB image are placed by their designators when they are the red,
/// green and blue of one metric, and in the order of the file otherwise.
/// </para>
/// </remarks>
internal sealed class CineonRowReader
{
    private readonly bool _bigEndian;
    private readonly int _channels;
    private readonly int _bits;
    private readonly int _width;
    private readonly int _cellBits;
    private readonly bool _leftJustified;
    private readonly bool _streamCells;
    private readonly int _fieldsPerCell;
    private readonly int[] _channelOrder;

    // The scaled value of every sample (8-bit samples for up to 8 bits, 16-bit ones above): null for 8 and 16-bit samples
    private readonly ushort[]? _scaleTable;

    public CineonRowReader(bool bigEndian, int channels, int bits, int width, byte packing, bool usesPixelCells, int[] channelOrder)
    {
        _bigEndian = bigEndian;
        _channels = channels;
        _bits = bits;
        _width = width;
        _channelOrder = channelOrder;
        var code = packing & 0x7F;
        var isStream = bits is 8 or 16 && !usesPixelCells;
        if (isStream)
        {
            _cellBits = bits;
            _leftJustified = true;
            _streamCells = true;
            _fieldsPerCell = 1;
        }
        else
        {
            _cellBits = GetCellBits(packing);
            if (_cellBits == 0)
                throw new ArgumentOutOfRangeException(nameof(packing), packing, "The Cineon packing has no cells.");

            _leftJustified = (code & 1) == 1;
            _streamCells = channels == 1 || (packing & 0x80) != 0;
            _fieldsPerCell = _cellBits / bits;
            if (!_streamCells)
            {
                _fieldsPerCell = Math.Min(_fieldsPerCell, channels);
            }
        }

        StoredLineLength = GetStoredLineLength(width, channels, bits, packing, usesPixelCells);
        SourcePixelFormat = PixelFormatWidening.GetWidenedFormat(DefaultPixelFormats.ForCineon(channels == 1, bits));
        _scaleTable = bits switch
        {
            8 or 16 => null,
            < 8 => SampleScaleTables.GetTo8Bit(bits),
            _ => SampleScaleTables.GetTo16Bit(bits),
        };
    }

    /// <summary>Gets the number of bytes of a stored line, without its end-of-line padding.</summary>
    public long StoredLineLength { get; }

    /// <summary>Gets the number of samples of a line.</summary>
    public int SamplesPerLine => _width * _channels;

    /// <summary>Gets the layout of the rows the reader writes.</summary>
    public PixelFormat SourcePixelFormat { get; }

    /// <summary>Gets whether a packing code has cells the reader knows for a depth: bit fields (0) are only read for 8 and 16-bit samples, which they store as streams.</summary>
    public static bool IsSupported(byte packing, int bits)
    {
        var code = packing & 0x7F;
        if (bits is 8 or 16)
            return code <= 6;

        return GetCellBits(packing) >= bits;
    }

    /// <summary>
    /// Determines whether note 1 of the format packs 8 or 16-bit samples in cells that a stream of samples does not have:
    /// several channels, cells larger than a sample, and at most one pixel per cell (the high bit of the packing is clear).
    /// </summary>
    public static bool HasPixelCells(int channels, int bits, byte packing)
        => bits is 8 or 16 && channels > 1 && (packing & 0x80) == 0 && GetCellBits(packing) > bits;

    /// <summary>Gets the number of bytes of a stored line, without its end-of-line padding.</summary>
    /// <param name="width">The number of pixels of the line.</param>
    /// <param name="channels">The number of channels.</param>
    /// <param name="bits">The number of bits of a sample.</param>
    /// <param name="packing">The packing field.</param>
    /// <param name="usesPixelCells">Whether 8 and 16-bit samples have the cells of the packing (<see cref="HasPixelCells"/>), rather than being a stream.</param>
    public static long GetStoredLineLength(int width, int channels, int bits, byte packing, bool usesPixelCells)
    {
        var cellBits = GetCellBits(packing);
        var fields = (long)width * channels;
        if (bits is 8 or 16 && !usesPixelCells)
        {
            // A stream of samples still ends its line on a cell boundary, as ImageMagick writes 8-bit samples
            var lineCell = Math.Max(cellBits, 8) / 8;
            return ((fields * bits / 8) + lineCell - 1) / lineCell * lineCell;
        }

        var fieldsPerCell = cellBits / bits;
        if (channels == 1 || (packing & 0x80) != 0)
            return (fields + fieldsPerCell - 1) / fieldsPerCell * (cellBits / 8);

        fieldsPerCell = Math.Min(fieldsPerCell, channels);
        return (long)width * ((channels + fieldsPerCell - 1) / fieldsPerCell) * (cellBits / 8);
    }

    /// <summary>Reads a stored line into a row of <see cref="SourcePixelFormat"/>.</summary>
    /// <param name="stored">The stored line: <see cref="StoredLineLength"/> bytes.</param>
    /// <param name="destination">The row.</param>
    /// <param name="samples">A buffer of <see cref="SamplesPerLine"/> samples.</param>
    public void ReadRow(ReadOnlySpan<byte> stored, Span<byte> destination, Span<uint> samples)
    {
        samples = samples[..SamplesPerLine];
        ReadSamples(stored, samples);

        // Samples are masked to their depth, so they index the table; 8 and 16-bit samples are kept as they are
        if (_scaleTable is { } table)
        {
            WriteRow(samples, destination, new SampleScaleTables.Table(table));
        }
        else
        {
            WriteRow(samples, destination, default(SampleScaleTables.Identity));
        }
    }

    private void WriteRow<TScaler>(ReadOnlySpan<uint> samples, Span<byte> destination, TScaler scaler)
        where TScaler : struct, SampleScaleTables.IScaler
    {
        if (_bits <= 8)
        {
            if (_channels == 1)
            {
                for (var x = 0; x < _width; x++)
                {
                    destination[x] = (byte)scaler.Scale(samples[x]);
                }

                return;
            }

            for (var x = 0; x < _width; x++)
            {
                for (var c = 0; c < 3; c++)
                {
                    destination[(x * 3) + c] = (byte)scaler.Scale(samples[(x * 3) + _channelOrder[c]]);
                }
            }

            return;
        }

        var wide = unsafe(MemoryMarshal.Cast<byte, ushort>(destination));
        if (_channels == 1)
        {
            for (var x = 0; x < _width; x++)
            {
                wide[x] = scaler.Scale(samples[x]);
            }

            return;
        }

        for (var x = 0; x < _width; x++)
        {
            for (var c = 0; c < 3; c++)
            {
                wide[(x * 4) + c] = scaler.Scale(samples[(x * 3) + _channelOrder[c]]);
            }

            wide[(x * 4) + 3] = ushort.MaxValue;
        }
    }

    /// <summary>Gets the stored samples of a line, as stored (not scaled), in the order of the file.</summary>
    internal void ReadSamples(ReadOnlySpan<byte> stored, Span<uint> samples)
    {
        if (_cellBits == 8 && _bits == 8)
        {
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = stored[i];
            }

            return;
        }

        if (_cellBits == 16 && _bits == 16)
        {
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = _bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(stored[(i * 2)..]) : BinaryPrimitives.ReadUInt16LittleEndian(stored[(i * 2)..]);
            }

            return;
        }

        var mask = (1u << _bits) - 1;
        var cellBytes = _cellBits / 8;
        var cell = 0;
        var i2 = 0;
        if (_streamCells)
        {
            while (i2 < samples.Length)
            {
                var count = Math.Min(_fieldsPerCell, samples.Length - i2);
                ReadCell(stored.Slice(cell * cellBytes, cellBytes), count, samples.Slice(i2, count), mask);
                i2 += count;
                cell++;
            }

            return;
        }

        for (var x = 0; x < _width; x++)
        {
            var remaining = _channels;
            while (remaining > 0)
            {
                var count = Math.Min(_fieldsPerCell, remaining);
                ReadCell(stored.Slice(cell * cellBytes, cellBytes), count, samples.Slice(i2, count), mask);
                i2 += count;
                remaining -= count;
                cell++;
            }
        }
    }

    /// <summary>Gets the number of bits of the cells of a packing, or 0 for bit fields and the user-defined packings.</summary>
    private static int GetCellBits(byte packing) => (packing & 0x7F) switch
    {
        1 or 2 => 8,
        3 or 4 => 16,
        5 or 6 => 32,
        _ => 0,
    };

    private void ReadCell(ReadOnlySpan<byte> cell, int count, Span<uint> fields, uint mask)
    {
        uint value = _cellBits switch
        {
            8 => cell[0],
            16 => _bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(cell) : BinaryPrimitives.ReadUInt16LittleEndian(cell),
            _ => _bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(cell) : BinaryPrimitives.ReadUInt32LittleEndian(cell),
        };

        for (var j = 0; j < count; j++)
        {
            var shift = _leftJustified ? _cellBits - (_bits * (j + 1)) : _bits * (count - 1 - j);
            fields[j] = (value >> shift) & mask;
        }
    }
}
