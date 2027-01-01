using System.IO.Compression;

namespace Meziantou.Framework.Imaging.Internals;

internal sealed partial class PngImageDataEncoder
{
    /// <summary>The unfiltered length from which the strategy is chosen: a shorter image has little to gain.</summary>
    private const int MinStrategyBytes = 32 * 1024;

    /// <summary>The length of each band of the sample: a few rows at least, so that the matches with the rows above are found.</summary>
    private const int SampleBandBytes = 16 * 1024;

    private const int MinSampleBytes = 64 * 1024;
    private const int MaxSampleBytes = 384 * 1024;

    /// <summary>The sample is one part of the image out of this number (out of twice this number at the fast levels).</summary>
    /// <remarks>
    /// Measured on 27 photographs: the ratio of the sizes of two strategies in the sample is within 1.2% of the one of the
    /// image (root mean square). Two bands twice as long have an error of 3%, and choose a file 5% larger for one of them.
    /// </remarks>
    private const int SampleRatio = 8;

    /// <summary>The levels up to this one are almost as fast as no search: the entropy of the filters would cost more than the time saved.</summary>
    private const int MaxFastLevel = 3;

    /// <summary>The advantage of the search for matches, in thousandths of its size: the error of the sample, twice as large at the fast levels.</summary>
    private const int StrategyMargin = 15;

    /// <summary>The entropy of the filtered bytes, in bits per byte, below which matches always save space.</summary>
    private const int MinStrategyEntropy = 2;

    /// <summary>
    /// Chooses the zlib strategy of the datastream from a sample of its scanlines. The filtered bytes of a photograph are
    /// mostly noise: the short matches that zlib finds there cost more than the literals they replace, and no search at all
    /// (<see cref="ZLibCompressionStrategy.HuffmanOnly"/>, or <see cref="ZLibCompressionStrategy.RunLengthEncoding"/>, which
    /// only finds repeated bytes) is both smaller and several times faster than a search. The sample is compressed with each
    /// of them and with the level of the encoder. The time saved pays for a better filter heuristic (<see cref="PngRowEntropy"/>).
    /// </summary>
    /// <param name="lease">The pixels of the image, unused when the datastream reads a scanline source.</param>
    private void ChooseStrategy(scoped in PixelLease lease)
    {
        _strategyPending = false;
        _settings = _settings with { Strategy = ZLibCompressionStrategy.Default, ByEntropy = false };
        var length = GetScanlineLength(_width);
        var total = (long)length * _height;
        if (total < MinStrategyBytes)
            return;

        // The full rows of an interlaced image say as much about its noise as the ones of its passes
        var bandHeight = (int)Math.Min((SampleBandBytes + length - 1) / length, _height);
        var isFast = _settings.Level <= MaxFastLevel;
        var sampleBytes = Math.Clamp(total / (isFast ? 2 * SampleRatio : SampleRatio), MinSampleBytes, MaxSampleBytes);
        var bandCount = (int)Math.Clamp(sampleBytes / ((long)length * bandHeight), 1, _height / bandHeight);

        // Flat areas, text and smooth gradients have a low entropy: nothing is compressed to know that matches suit them
        Span<int> counts = stackalloc int[256];
        counts.Clear();
        FilterSample(in lease, length, bandHeight, bandCount, counts, streams: default);
        var sampleLength = bandHeight * bandCount * (length + 1);
        var literalBits = PngRowEntropy.GetBits(counts, sampleLength);
        if (literalBits >= sampleLength * (long)MinStrategyEntropy)
        {
            Span<long> sizes = stackalloc long[2];
            CompressSample(in lease, length, bandHeight, bandCount, [ZLibCompressionStrategy.Default], sizes);
            var smallest = sizes[0] - (sizes[0] * (isFast ? 2 * StrategyMargin : StrategyMargin) / 1000);

            // The entropy is about the size of the literals: most images need no other trial
            if (literalBits / 8 < sizes[0] + (sizes[0] / 20))
            {
                ReadOnlySpan<ZLibCompressionStrategy> strategies = [ZLibCompressionStrategy.HuffmanOnly, ZLibCompressionStrategy.RunLengthEncoding];
                CompressSample(in lease, length, bandHeight, bandCount, strategies, sizes);
                for (var i = 0; i < strategies.Length; i++)
                {
                    if (sizes[i] < smallest)
                    {
                        smallest = sizes[i];
                        _settings = _settings with { Strategy = strategies[i], ByEntropy = !isFast };
                    }
                }
            }
        }

        // The first scanline of the datastream has no previous one
        _previous!.RawBuffer.AsSpan(0, GetScanlineLength(_passWidth)).Clear();
    }

    /// <summary>Compresses the sample with the level of the encoder and each strategy.</summary>
    private void CompressSample(scoped in PixelLease lease, int length, int bandHeight, int bandCount, ReadOnlySpan<ZLibCompressionStrategy> strategies, Span<long> sizes)
    {
        var counters = new CountingStream[strategies.Length];
        var streams = new DeflateStream[strategies.Length];
        try
        {
            for (var i = 0; i < streams.Length; i++)
            {
                counters[i] = new CountingStream();
                streams[i] = new DeflateStream(counters[i], new ZLibCompressionOptions { CompressionLevel = _settings.Level, CompressionStrategy = strategies[i] }, leaveOpen: true);
            }

            FilterSample(in lease, length, bandHeight, bandCount, counts: default, streams);
        }
        finally
        {
            foreach (var stream in streams)
            {
                stream?.Dispose();
            }
        }

        for (var i = 0; i < counters.Length; i++)
        {
            sizes[i] = counters[i].Count;
        }
    }

    /// <summary>Filters the scanlines of the sample, and counts their bytes or compresses them.</summary>
    private void FilterSample(scoped in PixelLease lease, int length, int bandHeight, int bandCount, Span<int> counts, ReadOnlySpan<DeflateStream> streams)
    {
        for (var band = 0; band < bandCount; band++)
        {
            var start = (int)((long)(_height - bandHeight) * ((2 * band) + 1) / (2 * bandCount));
            var previous = _previous!.RawBuffer.AsSpan(0, length);
            if (start == 0)
            {
                previous.Clear();
            }
            else
            {
                ReadScanline(in lease, start - 1, x0: 0, dx: 1, _width, previous);
            }

            for (var y = start; y < start + bandHeight; y++)
            {
                var current = _current!.RawBuffer.AsSpan(0, length);
                ReadScanline(in lease, y, x0: 0, dx: 1, _width, current);
                var filtered = FilterAdaptive(current, _previous!.RawBuffer.AsSpan(0, length), FilterDistance, length);
                (_current, _previous) = (_previous, _current);
                if (!counts.IsEmpty)
                {
                    foreach (var value in filtered)
                    {
                        counts[value]++;
                    }
                }

                foreach (var stream in streams)
                {
                    stream.Write(filtered);
                }
            }
        }
    }

    private sealed class CountingStream : Stream
    {
        public long Count { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Count += count;

        public override void Write(ReadOnlySpan<byte> buffer) => Count += buffer.Length;

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
