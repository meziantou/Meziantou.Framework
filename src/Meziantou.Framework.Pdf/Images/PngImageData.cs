using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Hashing;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The compressed image data of a PNG file, which <c>FlateDecode</c> reads with the PNG predictors (ISO 32000-2, 7.4.4.4):
/// the writer stores it as it is instead of compressing the samples of the image again.
/// </summary>
/// <remarks>
/// The file is not trusted: its data is used only when it decodes to the samples of the image, compared row by row, so that
/// what changes them (a color profile, a transparent color, a damaged file) does not need to be known here.
/// </remarks>
internal sealed class PngImageData
{
    private const int ChunkOverhead = 12;
    private const int HeaderLength = 13;

    // The data is inflated from small pieces, to know which part of it gives the rows of a band
    private const int PiecesPerImage = 2048;
    private const int MinPieceLength = 64;
    private const int MaxPieceLength = 8192;

    // The length of an image estimated from its bands is at most about 15% off: with more, the data is not inflated
    private const double MaxEstimatedRatio = 1.2;

    // The compression level that the header of zlib declares (RFC 1950, 2.2): 2 is the default one, 3 the best one. The data
    // of a faster level can be larger than what its bands tell
    private const int MinCompressionLevel = 2;

    // The parts of the data, in the chunks of the file
    private readonly ReadOnlyMemory<byte>[] _parts;
    private readonly int _length;

    private PngImageData(ReadOnlyMemory<byte>[] parts, int length)
    {
        _parts = parts;
        _length = length;
    }

    /// <summary>Finds the image data of a PNG file whose samples can be the ones of an image: not interlaced, without palette or alpha.</summary>
    /// <param name="file">The file. Its data is not copied.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="colors">The number of components of a sample: 1 (gray) or 3 (RGB).</param>
    /// <param name="bitsPerComponent">The bits of a component: 8 or 16.</param>
    /// <returns>The data, or <see langword="null"/> when the file is another one.</returns>
    public static PngImageData? Find(ReadOnlyMemory<byte> file, int width, int height, int colors, int bitsPerComponent)
    {
        var span = file.Span;
        ReadOnlySpan<byte> signature = [0x89, (byte)'P', (byte)'N', (byte)'G', (byte)'\r', (byte)'\n', 0x1A, (byte)'\n'];
        if (!span.StartsWith(signature) || !TryReadChunk(span, signature.Length, out var length) || length != HeaderLength || !span[(signature.Length + 4)..].StartsWith("IHDR"u8))
            return null;

        // The color types 0 (gray) and 2 (RGB), and the only compression and filter methods
        var header = span.Slice(signature.Length + 8, HeaderLength);
        if (BinaryPrimitives.ReadInt32BigEndian(header) != width || BinaryPrimitives.ReadInt32BigEndian(header[4..]) != height)
            return null;

        if (header[8] != bitsPerComponent || header[9] != (colors == 1 ? 0 : 2) || colors is not (1 or 3) || header[10..13].ContainsAnyExcept((byte)0))
            return null;

        var chunks = new List<ReadOnlyMemory<byte>>();
        var total = 0L;
        for (var position = signature.Length; TryReadChunk(span, position, out length); position += ChunkOverhead + length)
        {
            var type = span.Slice(position + 4, 4);
            if (type.SequenceEqual("IDAT"u8))
            {
                chunks.Add(file.Slice(position + 8, length));
                total += length;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                break;
            }
        }

        // The smallest zlib data: its header, an empty block and its checksum
        if (total is < 8 || total > Array.MaxLength)
            return null;

        return new PngImageData([.. chunks], (int)total);
    }

    /// <summary>Gets the data when it decodes to the samples of an image, and is about as small as what the writer would compress them to.</summary>
    /// <remarks>
    /// The bands of the writer are compressed without the rows before them, which makes them larger than the same rows in the
    /// data of the file: that the file uses fewer bytes for them is not enough. Its level must be at least the one of the
    /// writer, and its filters as good as the ones of the writer, once their bands are compressed the same way.
    /// </remarks>
    /// <param name="samples">The samples of the image.</param>
    /// <param name="predictor">The layout of the samples.</param>
    /// <param name="choice">How the writer would compress the samples.</param>
    /// <param name="data">The data, for <c>FlateDecode</c> with the parameters of <paramref name="predictor"/>.</param>
    public bool TryGetData(ReadOnlySpan<byte> samples, PdfPngPredictor predictor, PngPredictorChoice choice, out ReadOnlyMemory<byte> data)
    {
        data = default;
        var bands = choice.Bands;
        var rowLength = predictor.RowLength;
        if (bands.Count == 0 || samples.Length != (long)rowLength * bands.ImageRowCount)
            return false;

        var estimatedLength = (double)choice.BandsLength * bands.ImageRowCount / ((long)bands.Count * bands.RowCount);
        if (_length > estimatedLength * MaxEstimatedRatio)
            return false;

        // The header of zlib (RFC 1950, 2.2): Deflate, a window of at most 32 KB, no preset dictionary
        var (method, flags) = (GetByte(0), GetByte(1));
        if ((method & 0x0F) != 8 || method >> 4 > 7 || (flags & 0x20) != 0 || ((method << 8) | flags) % 31 != 0 || flags >> 6 < MinCompressionLevel)
            return false;

        var source = new PieceStream(_parts, Math.Clamp(_length / PiecesPerImage, MinPieceLength, MaxPieceLength));
        try
        {
            using var zlib = new ZLibStream(source, CompressionMode.Decompress);
            var recompressed = new LengthStream();
            using var recompressor = new ZLibStream(recompressed, PngPredictorSelector.GetCompressionOptions(choice.Strategy), leaveOpen: true);
            var row = new byte[rowLength + 1];
            var expected = new byte[rowLength];
            var checksum = Adler32.Compute([]);
            var (band, bandStart, bandsLength) = (0, 0L, 0L);
            for (var y = 0; y < bands.ImageRowCount; y++)
            {
                if (band < bands.Count && y == bands.GetFirstRow(band))
                {
                    bandStart = source.Position;
                }

                if (zlib.ReadAtLeast(row, row.Length, throwOnEndOfStream: false) < row.Length || row[0] > 4)
                    return false;

                // The filtered bytes of the samples of the image must be the ones of the file
                Predictor.FilterPngRow(row[0], samples, y, rowLength, predictor.BytesPerPixel, expected);
                if (!row.AsSpan(1).SequenceEqual(expected))
                    return false;

                checksum = Adler32.Append(checksum, row);
                if (band < bands.Count && y >= bands.GetFirstRow(band))
                {
                    recompressor.Write(row);
                    if (y == bands.GetFirstRow(band) + bands.RowCount - 1)
                    {
                        bandsLength += source.Position - bandStart;
                        if (bandsLength > choice.BandsLength)
                            return false;

                        band++;
                    }
                }
            }

            // The data ends with the last row and its checksum: nothing follows them
            var expectedChecksum = (uint)((GetByte(_length - 4) << 24) | (GetByte(_length - 3) << 16) | (GetByte(_length - 2) << 8) | GetByte(_length - 1));
            if (zlib.ReadByte() >= 0 || checksum != expectedChecksum)
                return false;

            recompressor.Dispose();
            if (recompressed.Length > choice.BandsLength)
                return false;
        }
        catch (InvalidDataException)
        {
            return false;
        }

        data = Join();
        return true;
    }

    private byte GetByte(int position)
    {
        foreach (var part in _parts)
        {
            if (position < part.Length)
                return part.Span[position];

            position -= part.Length;
        }

        throw new ArgumentOutOfRangeException(nameof(position));
    }

    /// <summary>Gets the whole data, which is copied only when it is in several chunks.</summary>
    private ReadOnlyMemory<byte> Join()
    {
        if (_parts is [var single])
            return single;

        var joined = new byte[_length];
        var offset = 0;
        foreach (var part in _parts)
        {
            part.CopyTo(joined.AsMemory(offset));
            offset += part.Length;
        }

        return joined;
    }

    /// <summary>Reads the length of the data of the chunk at a position, when the whole chunk is in the file.</summary>
    private static bool TryReadChunk(ReadOnlySpan<byte> file, int position, out int length)
    {
        length = 0;
        if (file.Length - position < ChunkOverhead)
            return false;

        length = BinaryPrimitives.ReadInt32BigEndian(file[position..]);
        return length >= 0 && length <= file.Length - position - ChunkOverhead;
    }

    /// <summary>A stream of some data that is read by pieces: its position tells which part of the data its reader has used.</summary>
    private sealed class PieceStream(ReadOnlyMemory<byte>[] parts, int pieceLength) : Stream
    {
        private long _position;
        private int _part;
        private int _partPosition;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            // A chunk can be empty
            while (_part < parts.Length && _partPosition == parts[_part].Length)
            {
                _part++;
                _partPosition = 0;
            }

            if (_part == parts.Length)
                return 0;

            var length = Math.Min(Math.Min(buffer.Length, pieceLength), parts[_part].Length - _partPosition);
            parts[_part].Span.Slice(_partPosition, length).CopyTo(buffer);
            _partPosition += length;
            _position += length;
            return length;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
