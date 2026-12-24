using System.IO.Compression;
using Meziantou.Framework.Pdf.Filters;

namespace Meziantou.Framework.Pdf.Writing;

/// <summary>
/// Tells whether the PNG predictors make the compressed samples of an image smaller, from bands of its rows: compressing
/// the whole image both ways doubles the time of a save, most of which is the compression of the photos.
/// </summary>
internal static class PngPredictorSelector
{
    // A smaller image is compressed both ways: its bands would be a large part of it
    private const int MinLength = 4 * 1024 * 1024;

    // The bands are spread over the image, and long enough for the matches of the compression (its window has 32 KB)
    private const int BandCount = 16;
    private const int BandLength = 64 * 1024;

    // The bands only decide when they tell the two ways apart, by more than what the rest of the image can change: a
    // drawing or a screenshot, whose few details make most of the compressed data, compresses well (and fast) both ways
    private const double MaxSizeRatio = 0.9;
    private const double MinCompressedRatio = 0.05;

    /// <summary>Gets the ways to compress samples, among which the smallest output is kept.</summary>
    /// <param name="samples">The samples.</param>
    /// <param name="rowLength">The number of bytes of a row.</param>
    /// <param name="bytesPerPixel">The number of bytes of a pixel.</param>
    public static PngPredictorCandidates GetCandidates(ReadOnlySpan<byte> samples, int rowLength, int bytesPerPixel)
    {
        var rows = samples.Length / rowLength;
        var bandRows = ((BandLength - 1) / rowLength) + 1;
        if (samples.Length < MinLength || rows / BandCount < bandRows * 2)
            return PngPredictorCandidates.Both;

        var unfiltered = new LengthStream();
        var predicted = new LengthStream();
        using (var unfilteredZlib = new ZLibStream(unfiltered, CompressionLevel.Optimal, leaveOpen: true))
        using (var predictedZlib = new ZLibStream(predicted, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var band = 0; band < BandCount; band++)
            {
                var row = (int)((long)(rows - bandRows) * band / (BandCount - 1));
                unfilteredZlib.Write(samples.Slice(row * rowLength, bandRows * rowLength));
                Predictor.EncodePng(samples, row, bandRows, rowLength, bytesPerPixel, predictedZlib);
            }
        }

        var (smallest, largest) = (Math.Min(unfiltered.Length, predicted.Length), Math.Max(unfiltered.Length, predicted.Length));
        if (smallest > largest * MaxSizeRatio || smallest < (long)BandCount * bandRows * rowLength * MinCompressedRatio)
            return PngPredictorCandidates.Both;

        return predicted.Length < unfiltered.Length ? PngPredictorCandidates.Png : PngPredictorCandidates.Unfiltered;
    }

    /// <summary>A stream that only counts the bytes written to it.</summary>
    private sealed class LengthStream : Stream
    {
        private long _length;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _length;

        public override long Position
        {
            get => _length;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => _length += count;

        public override void Write(ReadOnlySpan<byte> buffer) => _length += buffer.Length;
    }
}
