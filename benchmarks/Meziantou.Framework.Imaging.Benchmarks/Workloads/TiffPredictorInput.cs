using System.Buffers.Binary;
using System.IO.Compression;

namespace Meziantou.Framework.Imaging.Benchmarks.Workloads;

/// <summary>
/// Writes the TIFF inputs with the horizontal differencing predictor (<c>Predictor</c> 2), which <c>TiffEncoder</c> does
/// not write: one RGB or RGBA page, strips of 64 rows, every sample stored as its difference with the sample of the same
/// channel on its left, in the byte order the caller chooses. The strips are Deflate data of stored blocks, because the
/// predictor only applies to compressed data: the decompression costs little more than a copy. Without the predictor, it writes
/// the uncompressed 16-bit RGB pages (48 bits per pixel) that <c>TiffEncoder</c> does not write either.
/// </summary>
internal static class TiffPredictorInput
{
    private const int RowsPerStrip = 64;

    /// <summary>Encodes interleaved samples (8-bit, or 16-bit native-endian) as a TIFF file with the predictor.</summary>
    /// <param name="samples">The samples, row after row.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="samplesPerPixel">3 (RGB) or 4 (RGBA, unassociated alpha).</param>
    /// <param name="bitsPerSample">8 or 16.</param>
    /// <param name="bigEndian">Whether the file is big-endian (<c>MM</c>).</param>
    /// <param name="predictor">Whether the samples are stored as differences (<c>Predictor</c> 2) or as they are (<c>Predictor</c> 1).</param>
    public static byte[] Encode(ReadOnlySpan<byte> samples, int width, int height, int samplesPerPixel, int bitsPerSample, bool bigEndian, bool predictor = true)
    {
        var bytesPerSample = bitsPerSample / 8;
        var rowLength = width * samplesPerPixel * bytesPerSample;
        var strips = CreateStrips(samples, height, rowLength, samplesPerPixel, bytesPerSample, bigEndian, predictor);
        var stripCount = strips.Length;
        var tagCount = samplesPerPixel == 4 ? 12 : 11;
        const int IfdOffset = 8;
        var ifdLength = 2 + (tagCount * 12) + 4;
        var bitsOffset = IfdOffset + ifdLength;
        var offsetsOffset = bitsOffset + (samplesPerPixel * 2);
        var countsOffset = offsetsOffset + (stripCount * 4);
        var dataOffset = countsOffset + (stripCount * 4);
        var file = new byte[dataOffset + strips.Sum(strip => strip.Length)];
        var span = file.AsSpan();
        span[0] = span[1] = bigEndian ? (byte)'M' : (byte)'I';
        Write16(span[2..], 42);
        Write32(span[4..], IfdOffset);
        Write16(span[IfdOffset..], (ushort)tagCount);
        var entry = IfdOffset + 2;
        WriteEntry(256, 4, 1, (uint)width);
        WriteEntry(257, 4, 1, (uint)height);
        WriteEntry(258, 3, (uint)samplesPerPixel, (uint)bitsOffset);
        WriteEntry(259, 3, 1, predictor ? 8u : 1u);
        WriteEntry(262, 3, 1, 2);
        WriteEntry(273, 4, (uint)stripCount, stripCount == 1 ? (uint)dataOffset : (uint)offsetsOffset);
        WriteEntry(277, 3, 1, (uint)samplesPerPixel);
        WriteEntry(278, 4, 1, RowsPerStrip);
        WriteEntry(279, 4, (uint)stripCount, stripCount == 1 ? (uint)strips[0].Length : (uint)countsOffset);
        WriteEntry(284, 3, 1, 1);
        WriteEntry(317, 3, 1, predictor ? 2u : 1u);
        if (samplesPerPixel == 4)
        {
            WriteEntry(338, 3, 1, 2);
        }

        for (var i = 0; i < samplesPerPixel; i++)
        {
            Write16(span[(bitsOffset + (i * 2))..], (ushort)bitsPerSample);
        }

        var position = dataOffset;
        for (var strip = 0; strip < stripCount; strip++)
        {
            Write32(span[(offsetsOffset + (strip * 4))..], (uint)position);
            Write32(span[(countsOffset + (strip * 4))..], (uint)strips[strip].Length);
            strips[strip].CopyTo(span[position..]);
            position += strips[strip].Length;
        }

        return file;

        void WriteEntry(ushort tag, ushort type, uint count, uint value)
        {
            var target = file.AsSpan(entry);
            Write16(target, tag);
            Write16(target[2..], type);
            Write32(target[4..], count);
            if (type == 3 && count == 1)
            {
                Write16(target[8..], (ushort)value);
            }
            else
            {
                Write32(target[8..], value);
            }

            entry += 12;
        }

        void Write16(Span<byte> target, ushort value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt16BigEndian(target, value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(target, value);
            }
        }

        void Write32(Span<byte> target, uint value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt32BigEndian(target, value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(target, value);
            }
        }
    }

    private static byte[][] CreateStrips(ReadOnlySpan<byte> samples, int height, int rowLength, int samplesPerPixel, int bytesPerSample, bool bigEndian, bool predictor)
    {
        var strips = new byte[(height + RowsPerStrip - 1) / RowsPerStrip][];
        for (var strip = 0; strip < strips.Length; strip++)
        {
            var firstRow = strip * RowsPerStrip;
            var data = new byte[Math.Min(RowsPerStrip, height - firstRow) * rowLength];
            for (var offset = 0; offset < data.Length; offset += rowLength)
            {
                WriteRow(samples.Slice((firstRow * rowLength) + offset, rowLength), data.AsSpan(offset, rowLength), samplesPerPixel, bytesPerSample, bigEndian, predictor);
            }

            strips[strip] = predictor ? Store(data) : data;
        }

        return strips;
    }

    private static byte[] Store(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.NoCompression))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    private static void WriteRow(ReadOnlySpan<byte> source, Span<byte> target, int samplesPerPixel, int bytesPerSample, bool bigEndian, bool predictor)
    {
        for (var i = 0; i < source.Length / bytesPerSample; i++)
        {
            var left = predictor && i >= samplesPerPixel ? Read(source, i - samplesPerPixel, bytesPerSample) : 0;
            var difference = Read(source, i, bytesPerSample) - left;
            if (bytesPerSample == 1)
            {
                target[i] = (byte)difference;
            }
            else if (bigEndian)
            {
                BinaryPrimitives.WriteUInt16BigEndian(target[(i * 2)..], (ushort)difference);
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(target[(i * 2)..], (ushort)difference);
            }
        }

        static int Read(ReadOnlySpan<byte> row, int index, int bytesPerSample)
            => bytesPerSample == 1 ? row[index] : BitConverter.ToUInt16(row.Slice(index * 2, 2));
    }
}
