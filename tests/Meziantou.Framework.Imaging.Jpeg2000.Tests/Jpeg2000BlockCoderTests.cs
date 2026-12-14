using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// The coding passes of Rec. ITU-T T.800, Annex D: the context tables against the tables of the Recommendation, and the
/// block encoder against the block decoder (which the decoder tests compare with files written by OpenJPEG).
/// </summary>
public sealed class Jpeg2000BlockCoderTests
{
    private const uint West = Jpeg2000Tier1Tables.West;
    private const uint East = Jpeg2000Tier1Tables.East;
    private const uint North = Jpeg2000Tier1Tables.North;
    private const uint South = Jpeg2000Tier1Tables.South;
    private const uint NorthWest = Jpeg2000Tier1Tables.NorthWest;
    private const uint NorthEast = Jpeg2000Tier1Tables.NorthEast;
    private const uint SouthWest = Jpeg2000Tier1Tables.SouthWest;
    private const uint SouthEast = Jpeg2000Tier1Tables.SouthEast;

    [Fact]
    public void SignificanceContextsAreTheTableOfTheSpecification()
    {
        // Table D.1, for the LL and LH sub-bands: the horizontal neighbors first, then the vertical ones, then the diagonals
        var low = Jpeg2000Tier1Tables.GetZeroCodingContexts(Jpeg2000Tier1Tables.OrientationLowHorizontal);
        Assert.Equal(0, low[0]);
        Assert.Equal(1, low[(int)NorthWest]);
        Assert.Equal(2, low[(int)(NorthWest | SouthEast)]);
        Assert.Equal(2, low[(int)(NorthWest | NorthEast | SouthWest | SouthEast)]);
        Assert.Equal(3, low[(int)North]);
        Assert.Equal(3, low[(int)(South | NorthWest | NorthEast)]);
        Assert.Equal(4, low[(int)(North | South)]);
        Assert.Equal(5, low[(int)West]);
        Assert.Equal(6, low[(int)(East | SouthWest)]);
        Assert.Equal(7, low[(int)(East | North)]);
        Assert.Equal(7, low[(int)(West | North | South | NorthEast)]);
        Assert.Equal(8, low[(int)(West | East)]);
        Assert.Equal(8, low[0xFF]);

        // The HL sub-band exchanges the horizontal and the vertical neighbors
        var highLow = Jpeg2000Tier1Tables.GetZeroCodingContexts(Jpeg2000Tier1Tables.OrientationHighLow);
        for (var mask = 0u; mask < 256; mask++)
        {
            var exchanged = (mask & 0xF0) | ((mask & (West | East)) << 2) | ((mask & (North | South)) >> 2);
            Assert.Equal(low[(int)exchanged], highLow[(int)mask]);
        }

        // The HH sub-band: the diagonals first, then the sum of the others
        var diagonal = Jpeg2000Tier1Tables.GetZeroCodingContexts(Jpeg2000Tier1Tables.OrientationHighHigh);
        Assert.Equal(0, diagonal[0]);
        Assert.Equal(1, diagonal[(int)West]);
        Assert.Equal(2, diagonal[(int)(West | North)]);
        Assert.Equal(2, diagonal[(int)(West | East | North | South)]);
        Assert.Equal(3, diagonal[(int)NorthWest]);
        Assert.Equal(4, diagonal[(int)(NorthWest | South)]);
        Assert.Equal(5, diagonal[(int)(SouthEast | West | East)]);
        Assert.Equal(6, diagonal[(int)(NorthWest | SouthEast)]);
        Assert.Equal(7, diagonal[(int)(NorthWest | SouthEast | North)]);
        Assert.Equal(8, diagonal[(int)(NorthWest | NorthEast | SouthWest)]);
        Assert.Equal(8, diagonal[0xFF]);
    }

    [Theory]
    [InlineData(0, 0, 9, 0)]
    [InlineData(1, 0, 12, 0)]
    [InlineData(-1, 0, 12, 1)]
    [InlineData(0, 1, 10, 0)]
    [InlineData(0, -1, 10, 1)]
    [InlineData(1, 1, 13, 0)]
    [InlineData(1, -1, 11, 0)]
    [InlineData(-1, 1, 11, 1)]
    [InlineData(-1, -1, 13, 1)]
    public void SignContextsAreTheTableOfTheSpecification(int horizontal, int vertical, int context, int exclusiveOrBit)
    {
        // Tables D.2 and D.3: the contribution of the horizontal neighbors and of the vertical ones, each made of one
        // significant neighbor of that sign here, or of two neighbors that agree
        foreach (var both in new[] { false, true })
        {
            var flags = 0u;
            if (horizontal != 0)
            {
                flags |= West | (horizontal < 0 ? 1u << Jpeg2000Tier1Tables.NegativeShift : 0);
                if (both)
                {
                    flags |= East | (horizontal < 0 ? 1u << (Jpeg2000Tier1Tables.NegativeShift + 1) : 0);
                }
            }

            if (vertical != 0)
            {
                flags |= South | (vertical < 0 ? 1u << (Jpeg2000Tier1Tables.NegativeShift + 3) : 0);
                if (both)
                {
                    flags |= North | (vertical < 0 ? 1u << (Jpeg2000Tier1Tables.NegativeShift + 2) : 0);
                }
            }

            var entry = Jpeg2000Tier1Tables.GetSignContext(flags);
            Assert.Equal((context, exclusiveOrBit), (entry & 0x7F, entry >> 7));
        }

        // Two neighbors of opposite signs contribute nothing
        var opposite = West | East | (1u << Jpeg2000Tier1Tables.NegativeShift);
        Assert.Equal(9, Jpeg2000Tier1Tables.GetSignContext(opposite) & 0x7F);
    }

    [Fact]
    public void PooledPayloadWriterRejectsUseAfterDispose()
    {
        var scope = new AllocationScope(new ImageResourceLimits());
        using var writer = new PooledPayloadWriter(scope);
        writer.Write((byte)1);
        writer.Dispose();

        Assert.Throws<ObjectDisposedException>(() => writer.Write((byte)2));
        Assert.Throws<ObjectDisposedException>(() => writer.Write([3, 4]));
        Assert.Throws<ObjectDisposedException>(() => writer.WriteZeros(1));
        Assert.Throws<ObjectDisposedException>(() => writer.Reset());
        Assert.Throws<ObjectDisposedException>(() => writer.Truncate(0));
        Assert.Throws<ObjectDisposedException>(() => writer.PropagateCarry(0));
        Assert.Throws<ObjectDisposedException>(() => { _ = writer.WrittenSpan; });
        Assert.Throws<ObjectDisposedException>(() => { _ = writer.WrittenMemory; });
        Assert.Equal(0L, scope.LiveBytes);
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(4, 4, 8)]
    [InlineData(5, 7, 12)]
    [InlineData(64, 64, 9)]
    [InlineData(3, 64, 16)]
    [InlineData(1024, 4, 5)]
    [InlineData(4, 1024, 5)]
    [InlineData(64, 64, 30)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void EncodedCodeBlocksAreDecodedExactly(int width, int height, int bitPlanes)
    {
        var scope = new AllocationScope(new ImageResourceLimits());
        using var encoder = new Jpeg2000Tier1Encoder(scope);
        using var decoder = new Jpeg2000Tier1Decoder(scope);
        using var output = new PooledPayloadWriter(scope);
        var random = new Random(width + (height * 3) + bitPlanes);
        var samples = new int[width * height];
        var decoded = new int[width * height];
        foreach (var orientation in new[] { Jpeg2000Tier1Tables.OrientationLowHorizontal, Jpeg2000Tier1Tables.OrientationHighLow, Jpeg2000Tier1Tables.OrientationHighHigh })
        {
            // Sparse coefficients, as a sub-band has them, with a few large ones; the top bit-plane is used
            for (var i = 0; i < samples.Length; i++)
            {
                var magnitude = random.Next(4) == 0 ? random.Next(1 << bitPlanes) : random.Next(1 << (bitPlanes / 2));
                samples[i] = random.Next(2) == 0 || magnitude == 0 ? magnitude : magnitude | int.MinValue;
            }

            samples[random.Next(samples.Length)] = (1 << (bitPlanes - 1)) | int.MinValue;
            output.Reset();
            var coded = encoder.Encode(samples, width, height, orientation, output, out var length);
            Assert.Equal(bitPlanes, coded);
            Assert.Equal(output.Length, length);

            // The decoder returns twice the magnitude, plus one when every bit-plane is decoded
            Jpeg2000CodeBlockSegment[] segments = [new(0, length, (3 * bitPlanes) - 2)];
            decoder.Decode(decoded, width, height, orientation, style: 0, bitPlanes, output.WrittenSpan.ToArray(), segments);
            for (var i = 0; i < samples.Length; i++)
            {
                var magnitude = samples[i] & int.MaxValue;
                var expected = magnitude == 0 ? 0 : ((2 * (long)magnitude) + 1) | (samples[i] < 0 ? 0x80000000L : 0);
                Assert.Equal(expected, (uint)decoded[i], message: $"{width}x{height}, orientation {orientation}, coefficient {i}");
            }
        }
    }

    [Theory]
    [InlineData(1, 1, 3, false)]
    [InlineData(4, 4, 8, true)]
    [InlineData(5, 7, 12, false)]
    [InlineData(64, 64, 9, false)]
    [InlineData(64, 64, 9, true)]
    [InlineData(3, 64, 16, true)]
    [InlineData(32, 32, 20, false)]
    [InlineData(64, 64, 30, true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void EachCodingPassIsDecodedFromItsTruncatedSegment(int width, int height, int bitPlanes, bool isIrreversible)
    {
        var scope = new AllocationScope(new ImageResourceLimits());
        using var encoder = new Jpeg2000Tier1Encoder(scope);
        using var decoder = new Jpeg2000Tier1Decoder(scope);
        using var output = new PooledPayloadWriter(scope);
        var samples = new int[width * height];
        var decoded = new int[width * height];
        var expected = new int[width * height];
        var passes = new Jpeg2000CodingPass[Jpeg2000Tier1Encoder.MaxPasses];
        for (var seed = 0; seed < 12; seed++)
        {
            var random = new Random((seed * 1000) + width + (height * 3) + bitPlanes);
            var orientation = seed % 3 == 0 ? Jpeg2000Tier1Tables.OrientationLowHorizontal : seed % 3 == 1 ? Jpeg2000Tier1Tables.OrientationHighLow : Jpeg2000Tier1Tables.OrientationHighHigh;

            // Sparse coefficients, or runs of equal ones (long runs of the more probable symbol, at the top of the interval)
            for (var i = 0; i < samples.Length; i++)
            {
                var magnitude = seed % 4 == 3 ? (1 << (bitPlanes - 1)) | (i % 7 == 0 ? 1 : 0) : random.Next(4) == 0 ? random.Next(1 << bitPlanes) : random.Next(1 << (bitPlanes / 2));
                samples[i] = random.Next(2) == 0 || magnitude == 0 ? magnitude : magnitude | int.MinValue;
            }

            samples[random.Next(samples.Length)] = (1 << (bitPlanes - 1)) | int.MinValue;
            output.Reset();
            Assert.Equal(bitPlanes, encoder.Encode(samples, width, height, orientation, output, out var length, passes, isIrreversible));
            var data = output.WrittenSpan.ToArray();
            var passCount = (3 * bitPlanes) - 2;
            Assert.Equal(length, passes[passCount - 1].Length);

            // The squared error of the coefficients, before any pass, then after each one: a quantization index stands for
            // the middle of its interval, and a zero for itself
            var offset = isIrreversible ? 0.5 : 0;
            var error = samples.Sum(sample => Math.Pow(GetValue(sample), 2));
            var previousLength = 0;
            for (var pass = 0; pass < passCount; pass++)
            {
                var truncated = passes[pass].Length;
                Assert.InRange(truncated, previousLength, length);
                Assert.True(truncated == 0 || data[truncated - 1] != 0xFF, $"pass {pass} ends with an FF byte");
                previousLength = truncated;

                decoder.Decode(expected, width, height, orientation, style: 0, bitPlanes, data, [new(0, length, pass + 1)]);
                decoder.Decode(decoded, width, height, orientation, style: 0, bitPlanes, data[..truncated], [new(0, truncated, pass + 1)]);
                Assert.True(expected.AsSpan().SequenceEqual(decoded), $"{width}x{height}, seed {seed}: pass {pass} is not decoded from its {truncated} bytes (of {length}).");

                // The decoder returns twice the reconstructed magnitude; the reversible path halves it
                var after = 0.0;
                for (var i = 0; i < samples.Length; i++)
                {
                    var twice = decoded[i] & int.MaxValue;
                    var reconstruction = isIrreversible ? twice / 2.0 : twice / 2;
                    after += Math.Pow(GetValue(samples[i]) - reconstruction, 2);
                }

                Assert.Equal(error - after, passes[pass].Distortion, Math.Max(1e-9, error * 1e-12));
                error = after;
            }

            Assert.Equal(0, error);
            Assert.Equal(length, previousLength);

            double GetValue(int sample) => (sample & int.MaxValue) == 0 ? 0 : (sample & int.MaxValue) + offset;
        }
    }

    [Fact]
    public void ACodeBlockOfZerosIsNotCoded()
    {
        var scope = new AllocationScope(new ImageResourceLimits());
        using var encoder = new Jpeg2000Tier1Encoder(scope);
        using var output = new PooledPayloadWriter(scope);
        Assert.Equal(0, encoder.Encode(new int[16], 4, 4, Jpeg2000Tier1Tables.OrientationHighHigh, output, out var length));
        Assert.Equal((0, 0), (length, output.Length));
    }

    [Fact]
    public void MissingCodingPassesLeaveTheMiddleOfTheirRange()
    {
        // A coefficient of magnitude 5 in three bit-planes. With its first coding pass only (the cleanup pass of the
        // bit-plane 2), it is known to be between 4 and 7: twice 6, the middle of that range, is returned. Each bit-plane
        // then halves the range: between 4 and 5, then 5
        var scope = new AllocationScope(new ImageResourceLimits());
        using var encoder = new Jpeg2000Tier1Encoder(scope);
        using var decoder = new Jpeg2000Tier1Decoder(scope);
        using var output = new PooledPayloadWriter(scope);
        int[] samples = [5];
        Assert.Equal(3, encoder.Encode(samples, 1, 1, Jpeg2000Tier1Tables.OrientationLowHorizontal, output, out var length));
        var data = output.WrittenSpan.ToArray();
        var decoded = new int[1];
        foreach (var (passes, expected) in new[] { (1, 12), (3, 10), (4, 10), (6, 11), (7, 11) })
        {
            Jpeg2000CodeBlockSegment[] segments = [new(0, length, passes)];
            decoder.Decode(decoded, 1, 1, Jpeg2000Tier1Tables.OrientationLowHorizontal, style: 0, bitPlanes: 3, data, segments);
            Assert.Equal(expected, decoded[0], message: $"{passes} coding passes");
        }

        // More coding passes than three bit-planes have
        Jpeg2000CodeBlockSegment[] tooMany = [new(0, length, 8)];
        Assert.Throws<InvalidImageContentException>(() => decoder.Decode(decoded, 1, 1, Jpeg2000Tier1Tables.OrientationLowHorizontal, style: 0, bitPlanes: 3, data, tooMany));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 4)]
    [InlineData(5, 7)]
    [InlineData(64, 16)]
    [InlineData(63, 6)]
    [InlineData(130, 5)]
    [InlineData(256, 4)]
    [InlineData(4, 256)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ArbitrarySegmentsAreDecodedAsTheReferenceDoes(int width, int height)
    {
        // Every combination of the styles of the coding passes, on arbitrary bytes: the decoder is compared with the
        // procedures of Annex D applied coefficient by coefficient
        var scope = new AllocationScope(new ImageResourceLimits());
        using var decoder = new Jpeg2000Tier1Decoder(scope);
        var random = new Random((width * 2048) + height);
        var decoded = new int[width * height];
        for (var style = 0; style < 64; style++)
        {
            // Up to 30 bit-planes: the reference takes the sign of a neighbor from its coefficient, and 3 << 30 has that bit
            var bitPlanes = random.Next(1, width * height > 256 ? 8 : 31);
            var passCount = random.Next(1, (3 * bitPlanes) - 1);
            var data = new byte[random.Next(2) == 0 ? 8 + (width * height) : random.Next(1, 100)];
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = i > 0 && data[i - 1] == 0xFF && random.Next(50) != 0 ? (byte)random.Next(0x90) : random.Next(10) == 0 ? (byte)0xFF : (byte)(random.Next(256) & random.Next(256));
            }

            // Consecutive segments, which end where the style terminates the coder
            var segments = new List<Jpeg2000CodeBlockSegment>();
            var start = 0;
            var offset = 0;
            for (var pass = 0; pass < passCount; pass++)
            {
                if (pass != passCount - 1 && !Jpeg2000CodeBlockSegment.IsTerminatedAfter(pass, style))
                    continue;

                var length = random.Next(Math.Min(data.Length - offset, (data.Length / 4) + 8) + 1);
                segments.Add(new(offset, length, pass + 1 - start));
                offset += length;
                start = pass + 1;
            }

            var orientation = style % 3;
            var expected = new int[width * height];
            var isExpected = ReferenceBlockDecoder.TryDecode(expected, width, height, orientation, style, bitPlanes, data, segments);
            try
            {
                decoder.Decode(decoded, width, height, orientation, style, bitPlanes, data, segments.ToArray());
                Assert.True(isExpected);
                Assert.True(expected.AsSpan().SequenceEqual(decoded), $"{width}x{height}, style {style}, {passCount} passes of {bitPlanes} bit-planes");
            }
            catch (InvalidImageContentException)
            {
                Assert.False(isExpected);
            }
        }
    }

    /// <summary>The decoding procedures of Annex D, one coefficient at a time, with the arithmetic decoder of the flow charts of Annex C.</summary>
    private sealed class ReferenceBlockDecoder
    {
        private readonly int _width;
        private readonly int _height;
        private readonly int _orientation;
        private readonly bool _isVerticallyCausal;
        private readonly int[] _samples;
        private readonly bool[] _significant;
        private readonly bool[] _visited;
        private readonly bool[] _refined;
        private readonly byte[] _contexts = new byte[Jpeg2000Tier1Tables.ContextCount];
        private Jpeg2000MqDecoder _mq;
        private byte[]? _rawBits;
        private int _rawPosition;

        private ReferenceBlockDecoder(int[] samples, int width, int height, int orientation, int style)
        {
            _samples = samples;
            _width = width;
            _height = height;
            _orientation = orientation;
            _isVerticallyCausal = (style & Jpeg2000CodingStyle.StyleVerticallyCausal) != 0;
            _significant = new bool[samples.Length];
            _visited = new bool[samples.Length];
            _refined = new bool[samples.Length];
        }

        /// <returns><see langword="false"/> when a segmentation symbol is wrong.</returns>
        public static bool TryDecode(int[] samples, int width, int height, int orientation, int style, int bitPlanes, byte[] data, List<Jpeg2000CodeBlockSegment> segments)
        {
            var decoder = new ReferenceBlockDecoder(samples, width, height, orientation, style);
            Jpeg2000Tier1Tables.ResetContexts(decoder._contexts);
            var passCount = segments.Sum(segment => segment.PassCount);
            var pass = 0;
            foreach (var segment in segments)
            {
                var isRaw = (style & Jpeg2000CodingStyle.StyleBypass) != 0 && pass >= Jpeg2000CodeBlockSegment.FirstBypassPass && pass % 3 != 0;
                if (isRaw)
                {
                    decoder._rawBits = ReadRawBits(data.AsSpan(segment.Offset, segment.Length));
                    decoder._rawPosition = 0;
                }
                else
                {
                    decoder._rawBits = null;
                    decoder._mq.Initialize(data, segment.Offset, segment.Length);
                }

                for (var i = 0; i < segment.PassCount; i++, pass++)
                {
                    if ((style & Jpeg2000CodingStyle.StyleReset) != 0)
                    {
                        Jpeg2000Tier1Tables.ResetContexts(decoder._contexts);
                    }

                    decoder.DecodePass(pass % 3, bitPlanes - 1 - ((pass + 2) / 3));
                    if (pass % 3 != 0 || (style & Jpeg2000CodingStyle.StyleSegmentationSymbols) == 0)
                        continue;

                    var symbol = 0;
                    for (var bit = 0; bit < 4; bit++)
                    {
                        symbol = (symbol << 1) | decoder.Decode(Jpeg2000Tier1Tables.ContextUniform);
                    }

                    // The last symbol of a segment that was cut may be wrong
                    var isCut = passCount < (3 * bitPlanes) - 2 && !Jpeg2000CodeBlockSegment.IsTerminatedAfter(passCount - 1, style);
                    if (symbol != 0b1010 && !(isCut && pass == passCount - 1))
                        return false;
                }
            }

            return true;
        }

        private static byte[] ReadRawBits(ReadOnlySpan<byte> data)
        {
            var bits = new List<byte>();
            for (var i = 0; i < data.Length; i++)
            {
                for (var bit = i > 0 && data[i - 1] == 0xFF ? 6 : 7; bit >= 0; bit--)
                {
                    bits.Add((byte)((data[i] >> bit) & 1));
                }
            }

            return [.. bits];
        }

        private int Decode(int context)
        {
            if (_rawBits is not null)
                return _rawPosition < _rawBits.Length ? _rawBits[_rawPosition++] : 1;

            return _mq.Decode(ref _contexts[context]);
        }

        // The cleanup passes are the multiples of 3: the first pass is one
        private void DecodePass(int type, int plane)
        {
            for (var stripe = 0; stripe < _height; stripe += 4)
            {
                for (var x = 0; x < _width; x++)
                {
                    var end = Math.Min(stripe + 4, _height);
                    var y = stripe;
                    if (type == 0 && end - stripe == 4 && IsRunLengthColumn(x, stripe))
                    {
                        if (Decode(Jpeg2000Tier1Tables.ContextRunLength) == 0)
                            continue;

                        y += Decode(Jpeg2000Tier1Tables.ContextUniform) << 1;
                        y += Decode(Jpeg2000Tier1Tables.ContextUniform);
                        DecodeSign(x, y, plane);
                        y++;
                    }

                    for (; y < end; y++)
                    {
                        DecodeCoefficient(type, x, y, plane);
                    }
                }
            }

            if (type == 0)
            {
                Array.Clear(_visited);
            }
        }

        private bool IsRunLengthColumn(int x, int stripe)
        {
            for (var y = stripe; y < stripe + 4; y++)
            {
                var index = (y * _width) + x;
                if (_significant[index] || _visited[index] || GetNeighbors(x, y) != 0)
                    return false;
            }

            return true;
        }

        private void DecodeCoefficient(int type, int x, int y, int plane)
        {
            var index = (y * _width) + x;
            var neighbors = GetNeighbors(x, y) & Jpeg2000Tier1Tables.NeighborMask;
            if (type == 2)
            {
                if (_significant[index] && !_visited[index])
                {
                    var context = Jpeg2000Tier1Tables.ContextMagnitude + (_refined[index] ? 2 : neighbors != 0 ? 1 : 0);
                    _samples[index] += Decode(context) != 0 ? 1 << plane : -(1 << plane);
                    _refined[index] = true;
                }

                return;
            }

            if (_significant[index] || _visited[index] || (type == 1 && neighbors == 0))
                return;

            if (Decode(Jpeg2000Tier1Tables.GetZeroCodingContexts(_orientation)[(int)neighbors]) != 0)
            {
                DecodeSign(x, y, plane);
            }

            _visited[index] = type == 1;
        }

        private void DecodeSign(int x, int y, int plane)
        {
            // A raw sign is the bit itself
            var entry = Jpeg2000Tier1Tables.GetSignContext(GetNeighbors(x, y));
            var sign = Decode(entry & 0x7F) ^ (_rawBits is null ? entry >> 7 : 0);
            var index = (y * _width) + x;
            _samples[index] = (int)((3u << plane) | ((uint)sign << 31));
            _significant[index] = true;
        }

        private uint GetNeighbors(int x, int y)
        {
            return Get(-1, 0, West, 0) | Get(1, 0, East, 1) | Get(0, -1, North, 2) | Get(0, 1, South, 3)
                | Get(-1, -1, NorthWest, -1) | Get(1, -1, NorthEast, -1) | Get(-1, 1, SouthWest, -1) | Get(1, 1, SouthEast, -1);

            uint Get(int dx, int dy, uint flag, int sign)
            {
                var column = x + dx;
                var row = y + dy;
                if (column < 0 || column >= _width || row < 0 || row >= _height || (_isVerticallyCausal && dy == 1 && y % 4 == 3))
                    return 0;

                var index = (row * _width) + column;
                if (!_significant[index])
                    return 0;

                return flag | (sign >= 0 && _samples[index] < 0 ? 1u << (Jpeg2000Tier1Tables.NegativeShift + sign) : 0);
            }
        }
    }
}
