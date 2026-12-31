using System.Buffers.Binary;
using System.Security.Cryptography;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// JPEG XL identification and container rules, on files written by the reference tools (<see cref="JpegXlTestFiles"/>) and
/// on containers assembled around their codestreams: the image header, the frames a viewer shows, the metadata boxes, the
/// codestream split in parts, truncation and limits.
/// </summary>
public sealed class JpegXlDecoderTests
{
    /// <summary>The samples of these files are close to the middle of two levels: the last bit of a constant of the color transform changes them.</summary>
    [Theory]
    [InlineData("lossy-rgb16.jxl", "054643B0BC062B5CA6232E503A702113CA5B062F2E6C92A12CAB02CF81A79B57")]
    [InlineData("lossy-lf-frame.jxl", "0CA0C55E07B9383223AF3DEE2E4B0A15591192F2F9FA9B9E5B115D3131320F53")]
    [InlineData("lossy-no-filters.jxl", "4D77E33A6AD8F0C4BE2BCA1CCCB27ECF40D043026F53990577E64C1C54CF3B12")]
    [InlineData("lossy-rgb8-smooth.jxl", "A5855B5426E748C4485C0FDEAADCA795F3360A42B13745AE8716DE8888CB081E")]
    public void ALossyImageHasTheSamePixelsOnEveryPlatform(string fileName, string expectedHash)
    {
        using var image = Image.Load(File.ReadAllBytes(FixtureRoot.GetDirectory() / "jxl" / fileName));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        image.Frames[0].ProcessPixelBytes(pixels =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                hash.AppendData(pixels.GetRowSpan(y));
            }
        });

        Assert.Equal(expectedHash, Convert.ToHexString(hash.GetHashAndReset()));
    }

    public static TheoryData<string, int, int, PixelFormat, ImageColorModel, int, bool> Headers => new()
    {
        { nameof(JpegXlTestFiles.Rgb), 5, 3, PixelFormat.Rgb24, ImageColorModel.Rgb, 8, false },
        { nameof(JpegXlTestFiles.RgbaContainer), 5, 3, PixelFormat.Rgba32, ImageColorModel.Rgba, 8, true },
        { nameof(JpegXlTestFiles.Gray16Container), 5, 3, PixelFormat.Gray16, ImageColorModel.Grayscale, 16, false },
        { nameof(JpegXlTestFiles.SplitCodestreamWithXmp), 5, 3, PixelFormat.Rgb24, ImageColorModel.Rgb, 8, false },
        { nameof(JpegXlTestFiles.SplitCodestreamWithCompressedXmp), 5, 3, PixelFormat.Rgba32, ImageColorModel.Rgba, 8, true },
        { nameof(JpegXlTestFiles.Oriented12Bit), 3, 2, PixelFormat.Rgba64, ImageColorModel.Rgba, 12, true },
    };

    public static TheoryData<string> Files =>
    [
        nameof(JpegXlTestFiles.Rgb),
        nameof(JpegXlTestFiles.RgbaContainer),
        nameof(JpegXlTestFiles.Gray16Container),
        nameof(JpegXlTestFiles.SplitCodestreamWithXmp),
        nameof(JpegXlTestFiles.SplitCodestreamWithCompressedXmp),
        nameof(JpegXlTestFiles.Oriented12Bit),
        nameof(JpegXlTestFiles.LayeredAnimation),
    ];

    [Theory]
    [MemberData(nameof(Headers))]
    public void IdentifyReadsTheImageHeader(string file, int width, int height, PixelFormat pixelFormat, ImageColorModel colorModel, int bitsPerComponent, bool hasAlpha)
    {
        var data = GetFile(file);
        Assert.Equal(ImageFormat.JpegXl, Image.DetectFormat(data));
        foreach (var mode in new[] { ImageIdentifyMode.Header, ImageIdentifyMode.FullScan })
        {
            var info = Image.Identify(data, new ImageIdentifyOptions { Mode = mode });
            Assert.Equal(ImageFormat.JpegXl, info.Format);
            Assert.Equal(ImageFormat.JpegXl, info.Metadata.SourceFormat);
            Assert.Equal((width, height), (info.Width, info.Height));
            Assert.Equal(pixelFormat, info.PixelFormat);
            Assert.Equal(colorModel, info.ColorModel);
            Assert.Equal(bitsPerComponent, info.BitsPerComponent);
            Assert.Equal(hasAlpha, info.MayHaveTransparency);
            Assert.Equal(1, info.FrameCount);
            Assert.False(info.IsAnimated);
            Assert.False(info.HasPosterFrame);
            Assert.Null(info.Animation);
            Assert.Null(info.Metadata.IccProfile);
            Assert.Null(info.Metadata.Cicp);
            Assert.Equal(mode, info.IdentifyMode);
        }
    }

    [Fact]
    public void TheStepsOfASplineFarFromTheFrameAreSkipped()
    {
        // A spline that goes 8 million samples to the right of a frame of 8 by 8 and comes back: only the spots near the
        // frame are computed, and those at its ends are drawn
        using var frame = new JpegXlImageBuffer(8, 8, colorChannelCount: 3, extraChannelCount: 0);
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheStepsOfASplineFarFromTheFrameAreSkipped));
        for (var channel = 0; channel < 3; channel++)
        {
            frame.Allocate(channel, scope);
            frame.GetRow(channel, 0, 8).Clear();
        }

        var color = new float[96];
        color[32] = 1;
        var sigma = new float[32];
        sigma[0] = 1;
        JpegXlSplines.DrawSpline(frame, 2, 2, [1 << 23, 0, -(1 << 24), 0], color, sigma, new WorkBudget(), TestContext.Current.CancellationToken);
        Assert.True(frame.GetRow(1, 2)[2] > 0);
        Assert.True(frame.GetRow(1, 2)[7] > 0);
        Assert.Equal(0, frame.GetRow(0, 2)[2]);
    }

    /// <summary>A spline shorter than the interval of its steps, each of which paints the whole frame, stops at the budget.</summary>
    [Fact]
    public void TheSpotsOfASplineAreChargedBeforeTheyAreDrawn()
    {
        const int Side = 64;
        var all = Draw(new WorkBudget());

        // Every spot adds about the same value to the center: 1,000 of them take 25 million units
        var work = new WorkBudget();
        work.Charge(WorkBudget.MinimumAllowance - 3_000_000);
        Assert.InRange(Draw(work), 0, all / 5);

        static float Draw(WorkBudget work)
        {
            using var frame = new JpegXlImageBuffer(Side, Side, colorChannelCount: 3, extraChannelCount: 0);
            var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheSpotsOfASplineAreChargedBeforeTheyAreDrawn));
            for (var channel = 0; channel < 3; channel++)
            {
                frame.Allocate(channel, scope);
                for (var y = 0; y < Side; y++)
                {
                    frame.GetRow(channel, y).Clear();
                }
            }

            var color = new float[96];
            color[32] = 1;
            var sigma = new float[32];
            sigma[0] = 1000;
            void DrawSpline() => JpegXlSplines.DrawSpline(frame, Side / 2, Side / 2, [500, 0, -1000, 0], color, sigma, work, TestContext.Current.CancellationToken);
            if (work.Used == 0)
            {
                DrawSpline();
            }
            else
            {
                Assert.Throws<ImageResourceLimitException>(DrawSpline);
            }

            return frame.GetRow(1, Side / 2)[Side / 2];
        }
    }

    /// <summary>
    /// A tree shared by many channels that have far fewer samples than it has nodes: copying it for each channel would take
    /// some 50 times as long as reading it.
    /// </summary>
    [Fact]
    public void ATreeIsNotCopiedForChannelsSmallerThanIt()
    {
        const int Channels = 1200;
        const int Side = 16;
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(ATreeIsNotCopiedForChannelsSmallerThanIt));
        var stream = new JpegXlHandwrittenCodestream();
        stream.WriteTree(depth: 17);
        stream.WriteBits(0b0011, 4);
        stream.WriteSamples(packedValue: 14, Side * Side * Channels);
        var data = stream.ToArray();
        var reader = new JpegXlBitReader(data, 0, data.Length);
        using var globalTree = JpegXlMaTree.Read(reader, scope, maxNodeCount: 1 << 20);
        using var image = new JpegXlModularImage(8);
        for (var channel = 0; channel < Channels; channel++)
        {
            image.AddChannel(Side, Side, 0, 0);
        }

        JpegXlModularDecoder.CopiedNodesOnCurrentThread = 0;
        JpegXlModularDecoder.Decode(reader, image, streamIndex: 0, globalTree, int.MaxValue, undoTransforms: false, new WorkBudget(), scope, TestContext.Current.CancellationToken);
        Assert.Equal(7, image.Channels[^1].Samples[^1]);
        Assert.True(globalTree.NodeCount > 1 << 17);
        Assert.True(JpegXlModularDecoder.CopiedNodesOnCurrentThread <= globalTree.NodeCount, $"{JpegXlModularDecoder.CopiedNodesOnCurrentThread} nodes are copied for a tree of {globalTree.NodeCount} nodes.");
    }

    /// <summary>
    /// A tree larger than its channels is walked as it is, with its decisions on the channel and on the sub-bitstream: the
    /// samples are those of the tree copied for each channel, which larger channels have.
    /// </summary>
    [Fact]
    public void ATreeGivesTheSameSamplesWhetherItIsCopiedOrNot()
    {
        // The leaves of the first channel are under the decision on the channel. Every decision of the other half is on the
        // property of its level: channel, sub-bitstream, row, column, then the neighbors
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(ATreeGivesTheSameSamplesWhetherItIsCopiedOrNot));
        var samples = new List<int[]>();
        foreach (var width in new[] { 5, 700 })
        {
            var stream = new JpegXlHandwrittenCodestream();
            stream.WriteBits(0, 1);
            stream.WriteBits(1, 1);
            stream.WriteBits(0, 2);
            stream.WriteTree(depth: 9, firstProperty: 0);
            for (var i = 0; i < 2 * width; i++)
            {
                stream.WriteValue((uint)(i % width * 7 % 100));
            }

            using var image = new JpegXlModularImage(8);
            image.AddChannel(width, 1, 0, 0);
            image.AddChannel(width, 1, 0, 0);
            var data = stream.ToArray();
            JpegXlModularDecoder.Decode(new JpegXlBitReader(data, 0, data.Length), image, streamIndex: 1, globalTree: null, int.MaxValue, undoTransforms: false, new WorkBudget(), scope, TestContext.Current.CancellationToken);
            samples.Add([.. image.Channels[1].Samples[..5]]);
        }

        Assert.Equal(samples[1], samples[0]);
        Assert.Equal([0, -4, 7, -11, 14], samples[0]);
    }

    /// <summary>Successive decisions on a property are searched: the search gives the leaf of the walk, on trees of every shape.</summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheSearchOfATreeGivesTheLeafOfTheWalk()
    {
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheSearchOfATreeGivesTheLeafOfTheWalk));
        var random = new Random(42);
        var longestRun = 0;
        for (var iteration = 0; iteration < 200; iteration++)
        {
            // Each leaf that is split restricts the range of values of a property, so that no decision is redundant. The
            // chains split the leaf that was just added
            var propertyCount = random.Next(1, 5);
            var isChain = random.Next(2) == 0;
            var nodes = new List<JpegXlMaTreeNode> { new() { Property = -1 } };
            var ranges = new List<(int Low, int High)[]> { Enumerable.Repeat((-100, 100), propertyCount).ToArray() };
            for (var split = random.Next(1, 90); split > 0; split--)
            {
                var index = isChain ? nodes.Count - 1 - random.Next(Math.Min(2, nodes.Count)) : random.Next(nodes.Count);
                var property = random.Next(4) == 0 ? random.Next(propertyCount) : 0;
                var (low, high) = ranges[index][property];
                if (!nodes[index].IsLeaf || low == high)
                    continue;

                var value = isChain ? (random.Next(2) == 0 ? low : high - 1) : random.Next(low, high);
                nodes[index] = new JpegXlMaTreeNode { Property = property, ValueOrOffset = value, LeftOrContext = nodes.Count, RightOrPredictor = nodes.Count + 1 };
                foreach (var range in new[] { (value + 1, high), (low, value) })
                {
                    nodes.Add(new JpegXlMaTreeNode { Property = -1 });
                    var child = ranges[index].ToArray();
                    child[property] = range;
                    ranges.Add(child);
                }
            }

            if (nodes[0].IsLeaf)
                continue;

            var tree = nodes.ToArray();
            var work = new int[tree.Length];
            var profile = JpegXlMaTreeProfile.Create(tree, work);
            longestRun = Math.Max(longestRun, profile.LongestRun);
            using var buffer = JpegXlMaTreeSearch.Create(tree, profile.Height, work, scope, out var search);
            var properties = new int[propertyCount];
            for (var sample = 0; sample < 200; sample++)
            {
                for (var i = 0; i < properties.Length; i++)
                {
                    properties[i] = random.Next(-105, 106);
                }

                var leaf = 0;
                while (!tree[leaf].IsLeaf)
                {
                    leaf = properties[tree[leaf].Property] > tree[leaf].ValueOrOffset ? tree[leaf].LeftOrContext : tree[leaf].RightOrPredictor;
                }

                long decisionCount = 0;
                Assert.Equal(leaf, search.GetLeaf(properties, ref decisionCount));
                Assert.True(decisionCount > 0);
            }
        }

        Assert.True(longestRun > JpegXlMaTreeSearch.MinRun);
    }

    /// <summary>
    /// A tree that compares a property with two thousand values one after the other takes a few comparisons per sample; when
    /// the property changes at each decision there is nothing to search, and the walk is charged to the budget of the input.
    /// </summary>
    [Fact]
    public void TheDecisionsOfATallTreeAreSearchedOrCharged()
    {
        var context = DecodeInContext(CreateFile(6));
        Assert.InRange(context.Tracker.Work.Used, 0, 10_000);

        Assert.Throws<ImageResourceLimitException>(() => DecodeInContext(CreateFile(6, 7)));

        static byte[] CreateFile(params ReadOnlySpan<uint> properties)
        {
            const int Side = 512;
            var file = JpegXlHandwrittenCodestream.CreateImage(Side, Side);
            var section = new JpegXlHandwrittenCodestream();
            section.BeginModularSection();
            section.WriteBits(0, 2);
            section.WriteChain(length: 2000, properties);

            // Every sample is below all the values: it reaches the end of the chain
            section.WriteSamples(packedValue: 99_999, 3 * Side * Side);
            file.WriteFrame(section, isLast: true);
            return file.ToArray();
        }
    }

    [Fact]
    public void ASplineThatDrawsNothingIsNotWalked()
    {
        // A spline that goes back and forth over the image 20,000 times, without thickness
        const uint Side = 1024;
        var file = JpegXlHandwrittenCodestream.CreateImage((int)Side, (int)Side);
        file.WriteFrame(CreateSplineSection(Side, controlPointCount: 20_000, sigma: 0), isLast: true, flags: JpegXlFrameHeader.FlagSplines);
        var context = DecodeInContext(file.ToArray());
        Assert.InRange(context.Tracker.Work.Used, 0, 10_000);
    }

    [Fact]
    public void TheStepsOfTheSplinesAreCharged()
    {
        // The format allows splines of billions of samples for this image: the steps of the two walks, then the 4 functions
        // and the spot of each one
        const uint Side = 256;
        const int StepCount = 100 * 255;
        var file = JpegXlHandwrittenCodestream.CreateImage((int)Side, (int)Side);
        file.WriteFrame(CreateSplineSection(Side, controlPointCount: 100, sigma: 1), isLast: true, flags: JpegXlFrameHeader.FlagSplines);
        var context = DecodeInContext(file.ToArray());
        Assert.InRange(context.Tracker.Work.Used, 30 * StepCount, 200 * StepCount);
    }

    /// <summary>Many palettes of one color of the same channel, each with the weighted predictor: each processes the samples again.</summary>
    [Fact]
    public void TheTransformsThatProcessTheSamplesAgainAreCharged()
    {
        // 24 units per sample for each palette, but 32 for each sample of the three channels
        const int Side = 64;
        var context = DecodeInContext(CreatePalettes(Side, count: 100));
        Assert.InRange(context.Tracker.Work.Used - (((100 * 24) - (3 * 32)) * Side * Side), 0, 100_000);

        // As many transforms as an encoder writes: nothing is charged beyond the channels
        context = DecodeInContext(CreatePalettes(Side, count: 4));
        Assert.InRange(context.Tracker.Work.Used, 0, 10_000);
    }

    [Fact]
    public void UndoingModularTransformsChecksCancellation()
    {
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(UndoingModularTransformsChecksCancellation));
        var data = WriteModularTransforms(withPalette: true, []);
        using var image = new JpegXlModularImage(8);
        image.AddChannel(1, 1, 0, 0);
        JpegXlModularDecoder.ReadTransforms(new JpegXlBitReader(data, 0, data.Length), image, TestContext.Current.CancellationToken);
        foreach (var channel in image.Channels)
        {
            channel.Allocate(scope);
        }

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => JpegXlModularDecoder.UndoTransforms(image, new WorkBudget(), scope, cancellation.Token));
        JpegXlModularDecoder.UndoTransforms(image, new WorkBudget(), scope, TestContext.Current.CancellationToken);
        Assert.Single(image.Channels);
    }

    /// <summary>A palette may be far larger than its image: 50 palettes of 70,000 colors of an image of one sample.</summary>
    [Fact]
    public void ThePalettesLargerThanTheImageAreCharged()
    {
        var context = DecodeInContext(CreatePalettes(side: 1, count: 50, colorCount: 70_000));
        Assert.InRange(context.Tracker.Work.Used - (50L * 70_000 * 16), 0, 100_000);
    }

    /// <summary>The frames received at once are read from where they are: what follows them is not moved for each of them.</summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DiscardingWhatIsReadMovesEachByteAtMostOnce()
    {
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(DiscardingWhatIsReadMovesEachByteAtMostOnce));
        var data = new byte[100_000];
        new Random(1).NextBytes(data);
        using (var buffer = new JpegXlCodestreamBuffer(scope))
        {
            buffer.Append(data);
            for (var position = 0; position < data.Length; position += 20)
            {
                Assert.True(buffer.Span[..20].SequenceEqual(data.AsSpan(position, 20)));
                Assert.Equal(data[position], buffer.Data[buffer.Offset]);
                buffer.Discard(20);
            }

            Assert.Equal(0, buffer.Length);
            Assert.Equal(0, buffer.MovedBytes);
        }

        // The bytes that arrive in parts, with a rest that is kept
        using (var buffer = new JpegXlCodestreamBuffer(scope))
        {
            buffer.Append(data.AsSpan(0, 1000));
            var position = 0;
            for (var received = 1000; received < data.Length; received += 100)
            {
                buffer.Append(data.AsSpan(received, 100));
                buffer.Discard(100);
                position += 100;
                Assert.True(buffer.Span.SequenceEqual(data.AsSpan(position, 1000)));
            }

            Assert.InRange(buffer.MovedBytes, 1, data.Length);
        }
    }

    /// <summary>The frames that are not shown are not counted by the limit of frames: each is charged, whatever its size.</summary>
    [Fact]
    public void TheHiddenFramesAreCharged()
    {
        var file = JpegXlHandwrittenCodestream.CreateImage(1, 1);
        var section = new JpegXlHandwrittenCodestream();
        section.BeginModularSection();
        section.WriteBits(0, 2);
        section.WriteTree(depth: 0);
        section.WriteSamples(packedValue: 2, 3);
        for (var i = 0; i < 1000; i++)
        {
            file.WriteFrame(section, isLast: false);
        }

        file.WriteFrame(section, isLast: true);
        var context = DecodeInContext(file.ToArray());
        Assert.InRange(context.Tracker.Work.Used, 1000 * 4096, 1000 * 16_384);
        Assert.Equal(1, context.Tracker.Frames);
    }

    /// <summary>
    /// A layer that is not shown is blended in the reference frame that it replaces: a thousand layers of one sample do not
    /// copy the image a thousand times.
    /// </summary>
    [Fact]
    public void TheHiddenLayersAreBlendedInPlace()
    {
        const int Side = 1024;
        var file = JpegXlHandwrittenCodestream.CreateImage(Side, Side);
        file.WriteFrame(CreateSection(packedValue: 200, Side * Side), isLast: false);
        for (uint i = 0; i < 1000; i++)
        {
            file.WriteFrame(CreateSection(packedValue: 2, 1), isLast: false, sampleAdded: (i % 100, i / 200));
        }

        file.WriteFrame(CreateSection(packedValue: 4, 1), isLast: true, sampleAdded: (3, 0));
        var data = file.ToArray();
        var context = DecodeInContext(data);
        Assert.InRange(context.Tracker.Work.Used, 0, 20_000_000);

        // Two layers add 1 to each of the first samples, and the last frame adds 2 to one of them
        using var image = Image.Load<Rgb24>(data);
        Assert.Equal(new Rgb24(102, 102, 102), image.Frames[0][0, 0]);
        Assert.Equal(new Rgb24(104, 104, 104), image.Frames[0][3, 0]);
        Assert.Equal(new Rgb24(102, 102, 102), image.Frames[0][99, 4]);
        Assert.Equal(new Rgb24(100, 100, 100), image.Frames[0][99, 5]);
        Assert.Equal(new Rgb24(100, 100, 100), image.Frames[0][100, 0]);

        static JpegXlHandwrittenCodestream CreateSection(uint packedValue, int sampleCount)
        {
            var section = new JpegXlHandwrittenCodestream();
            section.BeginModularSection();
            section.WriteBits(0, 2);
            section.WriteTree(depth: 0);
            section.WriteSamples(packedValue, 3 * sampleCount);
            return section;
        }
    }

    /// <summary>
    /// A frame may store the orders of the coefficients of every transform, whatever the ones it uses: only those of its
    /// transforms are computed, and the values that are read are charged.
    /// </summary>
    [Fact]
    public void TheCoefficientOrdersAreComputedWhenTheyAreUsed()
    {
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheCoefficientOrdersAreComputedWhenTheyAreUsed));
        var stream = new JpegXlHandwrittenCodestream();
        stream.WriteU32(3, 0x1FFF, 13);
        stream.WriteCode();
        var valueCount = 0;
        for (var order = 0; order < JpegXlVarDctTables.OrderCount; order++)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                // The first coefficient after the lowest frequencies takes the last place
                var size = (uint)JpegXlCoefficientOrders.GetSize(order);
                var count = size - (size / 64);
                stream.WriteValues(count, count - 1, 0, 0);
                stream.WriteCopy(count - 3, distance: 0);
                valueCount += (int)size;
            }
        }

        var budget = new WorkBudget();
        using var orders = new JpegXlCoefficientOrders(1, scope, new JpegXlWorkMeter(budget, freeUnits: 0));
        var data = stream.ToArray();
        orders.ReadPass(new JpegXlBitReader(data, 0, data.Length), pass: 0);
        var read = budget.Used;
        Assert.Equal(valueCount * 5, read);

        for (var order = 0; order < JpegXlVarDctTables.OrderCount; order++)
        {
            var size = JpegXlCoefficientOrders.GetSize(order);
            var natural = new int[size];
            JpegXlCoefficientOrders.ComputeNaturalOrder(JpegXlVarDctTables.OrderRows[order], JpegXlVarDctTables.OrderColumns[order], natural);
            var first = size / 64;
            int[] expected = [.. natural[..first], natural[^1], .. natural[first..^1]];
            Assert.Equal(expected, orders.GetOrder(0, order, 1).ToArray());
            Assert.Equal(expected, orders.GetOrder(0, order, 1).ToArray());
        }

        // Each order of one channel out of three was computed, once
        Assert.Equal(valueCount / 3 * 40, budget.Used - read);
    }

    private static ImageCodecContext DecodeInContext(byte[] data)
    {
        var context = new ImageCodecContext(ImageConfiguration.Default, "test", TestContext.Current.CancellationToken);
        using var parser = JpegXlCodec.Instance.CreateDecodeParser(ImageDecodeRequest.Create(new ImageDecodeOptions(), pixelFormat: null), context);
        ImageInputPump.Run(data, parser, context).Dispose();
        return context;
    }

    /// <summary>
    /// The weighted predictor of a delta palette predicts every sample, those whose color is an entry of the palette included:
    /// the expected samples are those of djxl 0.12.0 and 0.13.0.
    /// </summary>
    [Fact]
    public void AWeightedDeltaPaletteRecordsTheErrorsOfEverySample()
    {
        int[] indexes =
        [
            2, 6, 3, 7, 3, 7, 3, 7, 4, 0, 4, 0,
            4, 1, 5, 1, 5, 1, 5, 2, 6, 2, 6, 2,
            7, 3, 7, 3, 7, 3, 0, 4, 0, 4, 0, 4,
            1, 5, 1, 5, 1, 6, 2, 6, 2, 6, 2, 7,
            3, 7, 3, 7, 4, 0, 4, 0, 4, 0, 5, 1,
            5, 1, 5, 2, 6, 2, 6, 2, 6, 3, 7, 3,
            7, 3, 7, 4, 0, 4, 0, 4, 1, 5, 1, 5,
            1, 5, 2, 6, 2, 6, 2, 7, 3, 7, 3, 7,
        ];
        byte[] expected =
        [
            5, 150, 10, 60, 10, 60, 10, 60, 200, 202, 200, 202,
            200, 158, 90, 46, 90, 59, 90, 159, 150, 180, 150, 166,
            60, 10, 60, 10, 60, 10, 66, 200, 189, 200, 185, 200,
            0, 90, 69, 90, 53, 150, 188, 150, 182, 150, 174, 60,
            10, 60, 10, 60, 200, 202, 200, 173, 200, 187, 90, 57,
            90, 58, 90, 149, 150, 180, 150, 176, 150, 10, 60, 10,
            60, 10, 60, 200, 195, 200, 188, 200, 101, 90, 52, 90,
            15, 90, 144, 150, 188, 150, 173, 60, 10, 60, 10, 60,
        ];
        using var image = Image.Load<Rgb24>(CreatePalette(12, 8, deltas: [2, -3, 5], colors: [10, 200, 90, 150, 60], predictor: 6, indexes));
        Assert.Equal(expected, GetRedSamples(image));
    }

    /// <summary>The last index of a palette without colors is -1, which is a difference of 0; the negative indexes are 0, the first implicit color.</summary>
    [Fact]
    public void AOneChannelPaletteWithoutColorsIsReadLikeLibjxl()
    {
        // The samples of djxl 0.13.0 and of Apple ImageIO
        using var image = Image.Load<Rgb24>(CreatePalette(8, 1, deltas: [], colors: [], predictor: 0, [0, 1, 2, 50, 100, -1, -2, -3]));
        Assert.Equal<byte>([0, 0, 0, 0, 0, 32, 32, 32], GetRedSamples(image));

        // With colors, an index outside the palette is its first or its last one
        using var clamped = Image.Load<Rgb24>(CreatePalette(5, 1, deltas: [], colors: [7, 90], predictor: 0, [-4, 0, 1, 2, 80]));
        Assert.Equal<byte>([7, 7, 90, 90, 90], GetRedSamples(clamped));
    }

    /// <summary>
    /// An empty channel longer than a group ends the channels of the global section, as in libjxl since 0.12: the small
    /// channels that follow it are coded in the groups only.
    /// </summary>
    [Fact]
    public void ASqueezedColumnWithEmptyChannelsIsDecoded()
    {
        using var image = Image.Load<Rgb24>(JpegXlTestFiles.SqueezedColumn);
        Assert.Equal((1, 512), (image.Width, image.Height));
        for (var y = 0; y < 512; y++)
        {
            Assert.Equal(new Rgb24((byte)((y * 37) + 11), (byte)(y * 5), (byte)(y * y / 1024)), image.Frames[0][0, y]);
        }
    }

    /// <summary>
    /// The system gamma of the display is undone for a grayscale HLG image like for a color one, and the white point of a
    /// grayscale image does not change its samples.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AGrayscaleXybImageIsConvertedToItsColorEncoding(bool isHlg)
    {
        using var image = Image.Load(isHlg ? JpegXlTestFiles.GrayHlg : JpegXlTestFiles.GrayDciWhitePoint);
        Assert.Equal((PixelFormat.Gray8, 16, 8), (image.PixelFormat, image.Width, image.Height));

        // A code point names a white point with primaries, which a grayscale image does not have: a profile describes the white point
        Assert.Equal(isHlg ? new CicpColorDescription(1, 18, 0, fullRange: true) : null, image.Metadata.Cicp);
        Assert.Equal(!isHlg, image.Metadata.IccProfile is not null);
        var samples = new byte[16 * 8];
        image.Frames[0].CopyPixelBytesTo(samples);
        var expected = isHlg ? JpegXlTestFiles.GrayHlgSamples : JpegXlTestFiles.GrayDciWhitePointSamples;
        for (var i = 0; i < samples.Length; i++)
        {
            Assert.True(Math.Abs(samples[i] - expected[i]) <= 1, $"sample {i}: {samples[i]} instead of {expected[i]}");
        }
    }

    /// <summary>
    /// The noise of a frame is synthesized a row of groups at a time: the image loads with less memory than the noise of the
    /// whole frame takes, and the samples on both sides of the edges of the groups are those of djxl 0.13.0.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void TheNoiseOfAFrameIsSynthesizedInBoundedMemory(int workers)
    {
        (int X, int Y, Rgb24 Color)[] expected =
        [
            (0, 0, new Rgb24(123, 132, 92)), (256, 0, new Rgb24(118, 129, 89)), (1499, 0, new Rgb24(118, 129, 90)),
            (0, 1, new Rgb24(119, 128, 88)), (256, 1, new Rgb24(121, 131, 91)), (1499, 1, new Rgb24(121, 131, 92)),
            (0, 254, new Rgb24(118, 129, 88)), (256, 254, new Rgb24(122, 132, 91)), (1499, 254, new Rgb24(122, 132, 91)),
            (0, 255, new Rgb24(118, 128, 88)), (256, 255, new Rgb24(119, 128, 88)), (1499, 255, new Rgb24(121, 131, 91)),
            (0, 256, new Rgb24(119, 130, 88)), (256, 256, new Rgb24(119, 130, 88)), (1499, 256, new Rgb24(119, 129, 88)),
            (0, 257, new Rgb24(120, 130, 89)), (256, 257, new Rgb24(122, 131, 90)), (1499, 257, new Rgb24(119, 129, 89)),
            (0, 509, new Rgb24(123, 132, 91)), (256, 509, new Rgb24(118, 128, 87)), (1499, 509, new Rgb24(118, 128, 87)),
            (0, 510, new Rgb24(119, 130, 89)), (256, 510, new Rgb24(121, 131, 90)), (1499, 510, new Rgb24(121, 132, 90)),
            (0, 767, new Rgb24(119, 129, 89)), (256, 767, new Rgb24(119, 129, 89)), (1499, 767, new Rgb24(119, 129, 89)),
            (0, 768, new Rgb24(121, 131, 90)), (256, 768, new Rgb24(120, 131, 89)), (1499, 768, new Rgb24(119, 129, 88)),
            (0, 898, new Rgb24(119, 129, 89)), (256, 898, new Rgb24(119, 130, 90)), (1499, 898, new Rgb24(120, 130, 90)),
            (0, 899, new Rgb24(121, 131, 90)), (256, 899, new Rgb24(121, 132, 91)), (1499, 899, new Rgb24(120, 130, 90)),
        ];
        var options = new ImageDecodeOptions
        {
            Configuration = new ImageConfiguration
            {
                MaxDegreeOfParallelism = workers,
                Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 32L * 1024 * 1024 },
            },
        };
        using var image = Image.Load<Rgb24>(JpegXlTestFiles.FlatImageWithNoise, options);
        Assert.Equal((1500, 900), (image.Width, image.Height));
        foreach (var (x, y, color) in expected)
        {
            var actual = image.Frames[0][x, y];
            Assert.True(Math.Abs(actual.R - color.R) <= 1 && Math.Abs(actual.G - color.G) <= 1 && Math.Abs(actual.B - color.B) <= 1, $"({x}, {y}): {actual} instead of {color}");
        }

        using var sequential = Image.Load<Rgb24>(JpegXlTestFiles.FlatImageWithNoise, new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = 1 } });
        Assert.Equal(GetRedSamples(sequential), GetRedSamples(image));
    }

    private static byte[] GetRedSamples(Image<Rgb24> image)
    {
        var pixels = new Rgb24[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        return Array.ConvertAll(pixels, pixel => pixel.R);
    }

    /// <summary>Writes a Modular frame whose first channel is a palette of its values: the differences first, then the colors. The other channels are 0.</summary>
    private static byte[] CreatePalette(int width, int height, int[] deltas, int[] colors, uint predictor, int[] indexes)
    {
        Assert.HasCount(width * height, indexes);
        var file = JpegXlHandwrittenCodestream.CreateImage(width, height);
        var section = new JpegXlHandwrittenCodestream();
        section.BeginModularSection();
        section.WriteBits(1, 2);
        section.WriteBits(1, 2);
        section.WriteU32(0, 0, 3);
        section.WriteBits(0, 2);
        section.WriteU32(0, (uint)colors.Length, 8);
        if (deltas.Length == 0)
        {
            section.WriteBits(0, 2);
        }
        else
        {
            section.WriteU32(1, (uint)deltas.Length - 1, 8);
        }

        section.WriteBits(predictor, 4);
        section.WriteTree(depth: 0);
        foreach (var value in (int[])[.. deltas, .. colors, .. indexes])
        {
            section.WriteValue(value >= 0 ? 2 * (uint)value : (2 * (uint)-value) - 1);
        }

        section.WriteSamples(packedValue: 0, 2L * width * height);
        file.WriteFrame(section, isLast: true);
        return file.ToArray();
    }

    /// <summary>Writes a Modular frame with palettes of the first channel of samples, which have the weighted predictor.</summary>
    private static byte[] CreatePalettes(int side, int count, int colorCount = 0)
    {
        var file = JpegXlHandwrittenCodestream.CreateImage(side, side);
        var section = new JpegXlHandwrittenCodestream();
        section.BeginModularSection();
        if (count >= 18)
        {
            section.WriteU32(3, (uint)count - 18, 8);
        }
        else
        {
            section.WriteU32(2, (uint)count - 2, 4);
        }

        for (uint i = 0; i < count; i++)
        {
            // Each palette is a new first channel
            section.WriteBits(1, 2);
            if (i < 8)
            {
                section.WriteU32(0, i, 3);
            }
            else if (i < 72)
            {
                section.WriteU32(1, i - 8, 6);
            }
            else
            {
                section.WriteU32(2, i - 72, 10);
            }

            section.WriteBits(0, 2);
            if (colorCount == 0)
            {
                section.WriteU32(0, 0, 8);
            }
            else
            {
                section.WriteU32(3, (uint)colorCount - 5376, 16);
            }

            section.WriteU32(1, 0, 8);
            section.WriteBits(6, 4);
        }

        section.WriteTree(depth: 0);
        section.WriteSamples(packedValue: 0, ((long)count * (colorCount + 1)) + (3L * side * side));
        file.WriteFrame(section, isLast: true);
        return file.ToArray();
    }

    /// <summary>Writes the section of a frame of zeros with a spline whose control points are on the two sides of the frame, in turn.</summary>
    private static JpegXlHandwrittenCodestream CreateSplineSection(uint side, uint controlPointCount, uint sigma)
    {
        // One spline from (0, 0); its control points are the differences of the differences of their positions
        var section = new JpegXlHandwrittenCodestream();
        var distance = side - 1;
        section.WriteCode();
        section.WriteValues(0, 0, 0, 0, controlPointCount);
        section.WriteValues(2 * distance, 0, (4 * distance) - 1, 0, 4 * distance, 0);
        section.WriteCopy((2 * controlPointCount) - 6, distance: 3);

        // The first coefficient of Y, then of the thickness: the others are zeros
        section.WriteValue(0);
        section.WriteCopy(31, distance: 0);
        section.WriteValues(20, 0);
        section.WriteCopy(62, distance: 0);
        section.WriteValues(sigma, 0);
        section.WriteCopy(30, distance: 0);

        section.WriteBits(0b11, 2);
        section.WriteTree(depth: 0);
        section.WriteBits(0b0011, 4);
        section.WriteSamples(packedValue: 0, 3L * side * side);
        return section;
    }

    [Fact]
    public void LayersAreNotCountedAsFrames()
    {
        // Three coded frames, the second of which has no duration: a viewer shows two images
        var data = JpegXlTestFiles.LayeredAnimation;
        var header = Image.Identify(data);
        Assert.True(header.IsAnimated);
        Assert.Null(header.FrameCount);
        Assert.NotNull(header.Animation);
        Assert.Null(header.Animation.TotalPlays);

        var scan = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        Assert.True(scan.IsAnimated);
        Assert.Equal(2, scan.FrameCount);
        Assert.Equal((4, 4, PixelFormat.Rgb24), (scan.Width, scan.Height, scan.PixelFormat));
    }

    [Fact]
    public void TheOrientationIsTheOneOfTheImageHeader()
    {
        // The size is the stored one: the orientation is reported, never applied
        var info = Image.Identify(JpegXlTestFiles.Oriented12Bit);
        Assert.Equal(ExifOrientation.RightTop, info.Metadata.Orientation);
        Assert.Equal((3, 2), (info.Width, info.Height));
    }

    [Theory]
    [InlineData(nameof(JpegXlTestFiles.SplitCodestreamWithXmp))]
    [InlineData(nameof(JpegXlTestFiles.SplitCodestreamWithCompressedXmp))]
    public void MetadataBoxesBeforeTheFramesAreReadByAHeaderIdentification(string file)
    {
        // The first part of the codestream holds the image header only; the XMP box, compressed or not, comes before the frames
        var data = GetFile(file);
        foreach (var mode in new[] { ImageIdentifyMode.Header, ImageIdentifyMode.FullScan })
        {
            var info = Image.Identify(data, new ImageIdentifyOptions { Mode = mode });
            Assert.NotNull(info.Metadata.XmpProfile);
            Assert.Equal(JpegXlTestFiles.XmpPacket, info.Metadata.XmpProfile.Data.Span);
            Assert.Null(info.Metadata.ExifProfile);
        }
    }

    [Fact]
    public void MetadataBoxesAfterTheCodestreamAreReadByAFullScan()
    {
        // 'Exif' payload: the offset of the TIFF header (2 bytes are skipped), then a little-endian TIFF header and an empty directory
        byte[] tiff = [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        byte[] data =
        [
            .. JpegXlTestFiles.ContainerStart,
            .. JpegXlTestFiles.Box("jxlc", JpegXlTestFiles.Rgb),
            .. JpegXlTestFiles.Box("Exif", [0, 0, 0, 2, 0xAA, 0xBB, .. tiff]),
            .. JpegXlTestFiles.Box("xml ", JpegXlTestFiles.XmpPacket),
            .. JpegXlTestFiles.Box("xml ", "<second/>"u8),
            .. JpegXlTestFiles.Box("free", [1, 2, 3]),
        ];

        var header = Image.Identify(data);
        Assert.Null(header.Metadata.ExifProfile);
        Assert.Null(header.Metadata.XmpProfile);

        var scan = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        Assert.NotNull(scan.Metadata.ExifProfile);
        Assert.Equal(tiff, scan.Metadata.ExifProfile.Data.Span);
        Assert.NotNull(scan.Metadata.XmpProfile);
        Assert.Equal(JpegXlTestFiles.XmpPacket, scan.Metadata.XmpProfile.Data.Span);

        // The orientation comes from the image header, whatever the EXIF block says
        Assert.Equal(ExifOrientation.TopLeft, scan.Metadata.Orientation);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task EveryInputVariantIdentifiesTheSameImage(string file)
    {
        var data = GetFile(file);
        foreach (var mode in new[] { ImageIdentifyMode.Header, ImageIdentifyMode.FullScan })
        {
            var options = new ImageIdentifyOptions { Mode = mode };
            var expected = Describe(Image.Identify(data, options));
            foreach (var variant in InputVariants.All)
            {
                var info = await InputVariants.IdentifyAsync(variant, data, ImageFormat.JpegXl, options, XunitCancellationToken);
                Assert.Equal(expected, Describe(info), message: $"{variant}, {mode}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void ACodestreamSplitAnywhereIsTheSameImage(string file)
    {
        // Parts of the codestream may end anywhere: inside the image header, inside a table of contents, inside a section
        var data = GetFile(file);
        if (!data.AsSpan().StartsWith([(byte)0xFF, (byte)0x0A]))
            return;

        var options = new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan };
        var expected = Describe(Image.Identify(data, options));
        for (var split = 0; split <= data.Length; split++)
        {
            var container = JpegXlTestFiles.WrapInParts(data, split);
            Assert.Equal(expected, Describe(Image.Identify(container, options)), message: $"split at {split}");
        }

        var three = JpegXlTestFiles.WrapInParts(data, 1, 1, data.Length / 2);
        Assert.Equal(expected, Describe(Image.Identify(three, options)));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void TruncationIsNeverACleanEnd(string file)
    {
        // A full scan needs every byte of these files: each proper prefix that is still recognized is invalid
        var data = GetFile(file);
        var options = new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan };
        for (var length = 12; length < data.Length; length++)
        {
            var prefix = data.AsSpan(0, length).ToArray();
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(prefix, options));
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(new MemoryStream(prefix), options));
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void AHeaderIdentificationStopsBeforeTheFrames(string file)
    {
        // The smallest encoded-byte limit that identifies the header is smaller than the file, and one byte less fails with the limit
        var data = GetFile(file);
        var required = -1;
        for (var limit = 1; limit <= data.Length && required < 0; limit++)
        {
            var options = new ImageIdentifyOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = limit } } };
            try
            {
                _ = Image.Identify(data, options);
                required = limit;
            }
            catch (ImageResourceLimitException exception)
            {
                Assert.Equal(ImageResourceLimitKind.EncodedBytes, exception.Kind);
            }
        }

        Assert.InRange(required, 3, data.Length - 1);
    }

    [Fact]
    public void LimitsAreCheckedOnTheImageHeader()
    {
        var data = JpegXlTestFiles.Rgb;
        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, Limits(new ImageResourceLimits { MaxWidth = 4 }))).Kind);
        Assert.Equal(ImageResourceLimitKind.Height, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, Limits(new ImageResourceLimits { MaxHeight = 2 }))).Kind);
        Assert.Equal(ImageResourceLimitKind.FramePixels, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, Limits(new ImageResourceLimits { MaxFramePixels = 14 }))).Kind);
        _ = Image.Identify(data, Limits(new ImageResourceLimits { MaxWidth = 5, MaxHeight = 3, MaxFramePixels = 15 }));

        // The frames of an animation are counted by a full scan only, and a layer is not a frame
        var animation = JpegXlTestFiles.LayeredAnimation;
        _ = Image.Identify(animation, Limits(new ImageResourceLimits { MaxFrames = 1 }));
        _ = Image.Identify(animation, Limits(new ImageResourceLimits { MaxFrames = 2 }, ImageIdentifyMode.FullScan));
        Assert.Equal(ImageResourceLimitKind.Frames, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(animation, Limits(new ImageResourceLimits { MaxFrames = 1 }, ImageIdentifyMode.FullScan))).Kind);

        // The XMP packet of 38 bytes is charged to the metadata limit before it is kept
        var metadata = JpegXlTestFiles.SplitCodestreamWithXmp;
        _ = Image.Identify(metadata, Limits(new ImageResourceLimits { MaxMetadataBytes = 38 }));
        Assert.Equal(ImageResourceLimitKind.MetadataBytes, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(metadata, Limits(new ImageResourceLimits { MaxMetadataBytes = 37 }))).Kind);
        var compressed = JpegXlTestFiles.SplitCodestreamWithCompressedXmp;
        _ = Image.Identify(compressed, Limits(new ImageResourceLimits { MaxMetadataBytes = 38 }));
        Assert.Equal(ImageResourceLimitKind.MetadataBytes, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(compressed, Limits(new ImageResourceLimits { MaxMetadataBytes = 37 }))).Kind);
    }

    [Fact]
    public void ContainerRulesAreEnforced()
    {
        var codestream = JpegXlTestFiles.Rgb;
        var options = new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan };
        byte[] signature = [0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A];
        byte[] part0 = [0, 0, 0, 0, .. codestream[..10]];
        byte[] part1Last = [0x80, 0, 0, 1, .. codestream[10..]];
        byte[] part1 = [0, 0, 0, 1, .. codestream[10..]];
        byte[] part2Last = [0x80, 0, 0, 2, .. codestream[10..]];

        // The reference: the same boxes in a valid order
        byte[] valid = [.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlp", part0), .. JpegXlTestFiles.Box("jxlp", part1Last)];
        Assert.Equal(1, Image.Identify(valid, options).FrameCount);

        AssertInvalid([.. signature, .. JpegXlTestFiles.Box("jxlc", codestream)], "no file type box");
        AssertInvalid([.. signature, .. JpegXlTestFiles.Box("ftyp", "avif\0\0\0\0jxl "u8), .. JpegXlTestFiles.Box("jxlc", codestream)], "the brand is not 'jxl '");
        AssertInvalid([.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlc", codestream), .. JpegXlTestFiles.Box("jxlc", codestream)], "two codestreams");
        AssertInvalid([.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlp", part0), .. JpegXlTestFiles.Box("jxlc", codestream)], "a codestream box after a part");
        AssertInvalid([.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlp", part0), .. JpegXlTestFiles.Box("jxlp", part2Last)], "a part is missing");
        AssertInvalid([.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlp", part1), .. JpegXlTestFiles.Box("jxlp", part0)], "the parts are not in order");
        AssertInvalid([.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlp", part0), .. JpegXlTestFiles.Box("jxlp", part1Last), .. JpegXlTestFiles.Box("jxlp", part2Last)], "a part after the last one");
        AssertInvalid([.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlp", [0, 0, 0])], "a part without index");
        AssertInvalid([.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlp", part0), .. JpegXlTestFiles.Box("free", [1, 2, 3])], "the codestream is not complete");
        AssertInvalid([.. JpegXlTestFiles.ContainerStart, 0, 0, 0, 7, (byte)'j', (byte)'x', (byte)'l', (byte)'c', .. codestream], "a box smaller than its header");
        AssertInvalid([.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("brob", [(byte)'j', (byte)'x', (byte)'l', (byte)'c', 0x0B, 0x00, 0x80]), .. JpegXlTestFiles.Box("jxlc", codestream)], "a compressed codestream box");
        AssertInvalid([.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlc", codestream), 0, 0, 0], "bytes that are not a box after the last box");

        void AssertInvalid(byte[] data, string reason)
        {
            try
            {
                _ = Image.Identify(data, options);
            }
            catch (InvalidImageContentException)
            {
                return;
            }

            Assert.Fail($"The file is accepted: {reason}.");
        }
    }

    [Fact]
    public async Task BoxesMayUseTheLargeSizeAndTheLastOneMayExtendToTheEndOfTheInput()
    {
        var codestream = JpegXlTestFiles.Rgb;
        var options = new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan };
        var expected = Describe(Image.Identify(codestream, options));

        // A 64-bit size: the 32-bit field is 1 and the size follows the type
        byte[] large = [.. JpegXlTestFiles.ContainerStart, 0, 0, 0, 1, (byte)'j', (byte)'x', (byte)'l', (byte)'c', 0, 0, 0, 0, 0, 0, 0, (byte)(16 + codestream.Length), .. codestream];
        Assert.Equal(expected, Describe(Image.Identify(large, options)));

        // A size of 0: the box is the rest of the file, a codestream box or a box that is skipped
        byte[] toEnd = [.. JpegXlTestFiles.ContainerStart, 0, 0, 0, 0, (byte)'j', (byte)'x', (byte)'l', (byte)'c', .. codestream];
        Assert.Equal(expected, Describe(Image.Identify(toEnd, options)));
        byte[] skippedToEnd = [.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlc", codestream), 0, 0, 0, 0, (byte)'f', (byte)'r', (byte)'e', (byte)'e', 1, 2, 3];
        Assert.Equal(expected, Describe(Image.Identify(skippedToEnd, options)));

        // An XMP box that extends to the end of the input is read to that end
        byte[] metadataToEnd = [.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlc", codestream), 0, 0, 0, 0, (byte)'x', (byte)'m', (byte)'l', (byte)' ', .. JpegXlTestFiles.XmpPacket];
        foreach (var variant in InputVariants.All)
        {
            var info = await InputVariants.IdentifyAsync(variant, metadataToEnd, ImageFormat.JpegXl, options, XunitCancellationToken);
            Assert.NotNull(info.Metadata.XmpProfile);
            Assert.Equal(JpegXlTestFiles.XmpPacket, info.Metadata.XmpProfile.Data.Span);
        }
    }

    [Theory]
    [InlineData(nameof(JpegXlTestFiles.Rgb), 3)]
    [InlineData(nameof(JpegXlTestFiles.SplitCodestreamWithXmp), 3)]
    [InlineData(nameof(JpegXlTestFiles.RgbaContainer), 4)]
    [InlineData(nameof(JpegXlTestFiles.SplitCodestreamWithCompressedXmp), 4)]
    public void LosslessEightBitFilesDecodeToTheSamplesGivenToTheEncoder(string file, int channels)
    {
        // Sample i of the source (row by row, channel after channel) is (i * 37 + 11) mod 256
        using var image = Image.Load(GetFile(file));
        Assert.Equal(channels == 4 ? PixelFormat.Rgba32 : PixelFormat.Rgb24, image.PixelFormat);
        Assert.Equal((5, 3, 1), (image.Width, image.Height, image.Frames.Count));
        Assert.Null(image.Animation);
        using var typed = image.CloneAs<Rgba32>();
        for (var pixel = 0; pixel < 15; pixel++)
        {
            var expected = new Rgba32(Sample(pixel, 0), Sample(pixel, 1), Sample(pixel, 2), channels == 4 ? Sample(pixel, 3) : byte.MaxValue);
            Assert.Equal(expected, typed.Frames[0][pixel % 5, pixel / 5], message: $"pixel {pixel}");
        }

        byte Sample(int pixel, int channel) => (byte)((((pixel * channels) + channel) * 37) + 11);
    }

    [Fact]
    public void LosslessSixteenBitGrayDecodesToTheSamplesGivenToTheEncoder()
    {
        // Sample i of the source is (i * 3701 + 11) mod 65536: the low bits are kept
        using var image = Image.Load<Gray16>(JpegXlTestFiles.Gray16Container);
        Assert.Equal((5, 3, 1), (image.Width, image.Height, image.Frames.Count));
        for (var pixel = 0; pixel < 15; pixel++)
        {
            Assert.Equal((ushort)((pixel * 3701) + 11), image.Frames[0][pixel % 5, pixel / 5].Value, message: $"pixel {pixel}");
        }
    }

    [Fact]
    public void OtherBitDepthsAreScaledExactly()
    {
        // Every sample of the 12-bit file is 7 (color and alpha): round(7 * 65535 / 4095) = 112. The pixels are the stored ones
        using var image = Image.Load(JpegXlTestFiles.Oriented12Bit);
        Assert.Equal(PixelFormat.Rgba64, image.PixelFormat);
        Assert.Equal((3, 2), (image.Width, image.Height));
        Assert.Equal(ExifOrientation.RightTop, image.Metadata.Orientation);
        using var typed = image.CloneAs<Rgba64>();
        for (var pixel = 0; pixel < 6; pixel++)
        {
            Assert.Equal(new Rgba64(112, 112, 112, 112), typed.Frames[0][pixel % 3, pixel / 3]);
        }
    }

    [Theory]
    [MemberData(nameof(StillFiles))]
    public async Task EveryInputVariantLoadsTheSameImage(string file)
    {
        var data = GetFile(file);
        using var expected = Image.Load<Rgba64>(data);
        var expectedPixels = GetPixels(expected.Frames[0]);
        foreach (var variant in InputVariants.All)
        {
            using var image = await InputVariants.LoadAsync<Rgba64>(variant, data, ImageFormat.JpegXl, options: null, XunitCancellationToken);
            Assert.Equal(expectedPixels, GetPixels(image.Frames[0]));
            Assert.Equal(expected.Metadata.XmpProfile?.Data.Length, image.Metadata.XmpProfile?.Data.Length);
            await InputVariants.AssertEncodedByteLimitBoundaryAsync(variant, data, ImageFormat.JpegXl, XunitCancellationToken);
        }
    }

    [Theory]
    [MemberData(nameof(StillFiles))]
    public async Task ReadersProduceTheSameFramesAsEagerLoads(string file)
    {
        var data = GetFile(file);
        using var eager = Image.Load<Rgba64>(data);
        await using var reader = await Image.OpenReaderAsync<Rgba64>(new MemoryStream(data), cancellationToken: XunitCancellationToken);
        Assert.Equal((eager.Width, eager.Height), (reader.Info.Width, reader.Info.Height));
        using var frame = await reader.ReadFrameAsync(XunitCancellationToken);
        Assert.NotNull(frame);
        Assert.Equal(GetPixels(eager.Frames[0]), GetPixels(frame.Frames[0]));
        Assert.Null(await reader.ReadFrameAsync(XunitCancellationToken));
    }

    [Theory]
    [MemberData(nameof(StillFiles))]
    public void TruncatedFilesDoNotLoad(string file)
    {
        var data = GetFile(file);
        for (var length = 12; length < data.Length; length++)
        {
            var prefix = data.AsSpan(0, length).ToArray();
            Assert.Throws<InvalidImageContentException>(() => Image.Load(prefix).Dispose());
        }
    }

    [Fact]
    public void MetadataBoxesAfterTheCodestreamAreLoaded()
    {
        byte[] data = [.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlc", JpegXlTestFiles.Rgb), .. JpegXlTestFiles.Box("xml ", JpegXlTestFiles.XmpPacket)];
        using var image = Image.Load(data);
        Assert.NotNull(image.Metadata.XmpProfile);
        Assert.Equal(JpegXlTestFiles.XmpPacket, image.Metadata.XmpProfile.Data.Span);

        // A reader gives the metadata that follows the image with the image
        using var reader = Image.OpenReader<Rgb24>(new MemoryStream(data));
        using var frame = reader.ReadFrame();
        Assert.NotNull(frame);
        Assert.NotNull(frame.Metadata.XmpProfile);
        Assert.Equal(JpegXlTestFiles.XmpPacket, frame.Metadata.XmpProfile.Data.Span);
    }

    [Fact]
    public void PixelsThatAreDecodedWithoutBeingShownCountTowardTheTotal()
    {
        // Two frames of 4x4 pixels are shown; the layer between them has 2x2 pixels
        var animation = JpegXlTestFiles.LayeredAnimation;
        using (var image = Image.Load(animation, new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxTotalPixels = 36 } } }))
        {
            Assert.HasCount(2, image.Frames);
        }

        var exception = Assert.Throws<ImageResourceLimitException>(() => Image.Load(animation, new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxTotalPixels = 35 } } }));
        Assert.Equal(ImageResourceLimitKind.TotalPixels, exception.Kind);

        // The frame that is not shown has 16 pixels; the one that is shown has 36, 16 of them in the image
        var still = JpegXlTestFiles.FrameLargerThanTheImage;
        using (var image = Image.Load<Rgb24>(still, new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxTotalPixels = 52 } } }))
        {
            Assert.Equal((4, 4, 1), (image.Width, image.Height, image.Frames.Count));
            for (var pixel = 0; pixel < 16; pixel++)
            {
                Assert.Equal(new Rgb24(120, 120, 120), image.Frames[0][pixel % 4, pixel / 4]);
            }
        }

        exception = Assert.Throws<ImageResourceLimitException>(() => Image.Load(still, new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxTotalPixels = 51 } } }));
        Assert.Equal(ImageResourceLimitKind.TotalPixels, exception.Kind);

        // Every frame is checked against the limits of a frame, shown or not
        exception = Assert.Throws<ImageResourceLimitException>(() => Image.Load(still, new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 5 } } }));
        Assert.Equal(ImageResourceLimitKind.Width, exception.Kind);
        exception = Assert.Throws<ImageResourceLimitException>(() => Image.Identify(still, Limits(new ImageResourceLimits { MaxFramePixels = 35 }, ImageIdentifyMode.FullScan)));
        Assert.Equal(ImageResourceLimitKind.FramePixels, exception.Kind);
        _ = Image.Identify(still, Limits(new ImageResourceLimits { MaxFramePixels = 16 }));
    }

    [Fact]
    public void CustomPrimariesAndGammaAreDescribedByAnIccProfile()
    {
        // The samples are the stored ones: sample i of the source is (i * 37 + 11) mod 256
        using var image = Image.Load<Rgb24>(JpegXlTestFiles.CustomPrimariesAndGamma);
        for (var pixel = 0; pixel < 15; pixel++)
        {
            Assert.Equal(new Rgb24((byte)((pixel * 111) + 11), (byte)((pixel * 111) + 48), (byte)((pixel * 111) + 85)), image.Frames[0][pixel % 5, pixel / 5]);
        }

        Assert.Null(image.Metadata.Cicp);
        Assert.Equal(ColorTransferFunction.Srgb, image.Metadata.TransferFunction);
        var profile = image.Metadata.IccProfile;
        Assert.NotNull(profile);
        Assert.True(MetadataValidation.TryValidateIccProfile(profile.Data.Span, out _));
        Assert.Equal(IccProfileColorSpace.Rgb, profile.ColorSpace);
        Assert.Equal(IccProfileClass.Display, profile.ProfileClass);
        Assert.Equal(IccRenderingIntent.RelativeColorimetric, profile.RenderingIntent);

        // The primaries of Adobe RGB (1998) adapted from D65 to D50 with the linear Bradford transform, as published for
        // the D50 of ASTM E308 (Z = 0.82521; the ICC illuminant has Z = 0.8249, hence the tolerance)
        AssertNumbers(GetIccTag(profile, "rXYZ")[8..], 0.0005, 0.6097559, 0.3111242, 0.0194811);
        AssertNumbers(GetIccTag(profile, "gXYZ")[8..], 0.0005, 0.2052401, 0.6256560, 0.0608902);
        AssertNumbers(GetIccTag(profile, "bXYZ")[8..], 0.0005, 0.1492240, 0.0632197, 0.7448387);
        AssertNumbers(GetIccTag(profile, "chad")[8..], 0.0005, 1.0478112, 0.0228866, -0.0501270, 0.0295424, 0.9904844, -0.0170491, -0.0092345, 0.0150436, 0.7521316);

        // A parametricCurveType of function type 0: the decoding exponent is 1 / 0.4547
        foreach (var signature in (string[])["rTRC", "gTRC", "bTRC"])
        {
            var curve = GetIccTag(profile, signature);
            Assert.True(curve[..4].SequenceEqual("para"u8));
            Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(curve[8..]));
            AssertNumbers(curve[12..], 0.00002, 1 / 0.4547);
        }

        // Identification reports the same profile
        var info = Image.Identify(JpegXlTestFiles.CustomPrimariesAndGamma);
        Assert.NotNull(info.Metadata.IccProfile);
        Assert.Equal(profile.Data.Span, info.Metadata.IccProfile.Data.Span);
    }

    [Fact]
    public void GrayscaleWithACustomWhitePointIsDescribedByAGrayIccProfile()
    {
        using var image = Image.Load<Gray8>(JpegXlTestFiles.GrayCustomWhitePointAndGamma);
        for (var pixel = 0; pixel < 15; pixel++)
        {
            Assert.Equal((byte)((pixel * 37) + 11), image.Frames[0][pixel % 5, pixel / 5].Value);
        }

        Assert.Null(image.Metadata.Cicp);
        var profile = image.Metadata.IccProfile;
        Assert.NotNull(profile);
        Assert.True(MetadataValidation.TryValidateIccProfile(profile.Data.Span, out _));
        Assert.Equal(IccProfileColorSpace.Gray, profile.ColorSpace);
        Assert.Equal(IccRenderingIntent.Perceptual, profile.RenderingIntent);

        // The white of the profile is the illuminant of the connection space; the adaptation tag keeps the one of the image:
        // it maps the white point (x = 0.34, y = 0.35), that is X = 0.34 / 0.35 and Z = 0.31 / 0.35, to that illuminant
        AssertNumbers(GetIccTag(profile, "wtpt")[8..], 0.00002, 0.9642, 1, 0.8249);
        var adaptation = GetIccTag(profile, "chad")[8..];
        double[] white = [0.34 / 0.35, 1, 0.31 / 0.35];
        double[] illuminant = [0.9642, 1, 0.8249];
        for (var row = 0; row < 3; row++)
        {
            var value = 0.0;
            for (var column = 0; column < 3; column++)
            {
                value += BinaryPrimitives.ReadInt32BigEndian(adaptation[(4 * ((row * 3) + column))..]) / 65536.0 * white[column];
            }

            Assert.True(Math.Abs(value - illuminant[row]) < 0.0001, $"row {row}: {value}");
        }

        var curve = GetIccTag(profile, "kTRC");
        Assert.True(curve[..4].SequenceEqual("para"u8));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(curve[8..]));
        AssertNumbers(curve[12..], 0, 2);
    }

    [Fact]
    public void TheWhitePointEAndTheBt709CurveAreDescribedByAnIccProfile()
    {
        using var image = Image.Load(JpegXlTestFiles.WhitePointE);
        Assert.Equal(PixelFormat.Rgb24, image.PixelFormat);
        Assert.Null(image.Metadata.Cicp);
        var profile = image.Metadata.IccProfile;
        Assert.NotNull(profile);
        Assert.True(MetadataValidation.TryValidateIccProfile(profile.Data.Span, out _));
        Assert.Equal(IccRenderingIntent.Saturation, profile.RenderingIntent);

        // The colorants sum to the illuminant of the profile: white converts to the white of the connection space
        var sum = new int[3];
        foreach (var signature in (string[])["rXYZ", "gXYZ", "bXYZ"])
        {
            var colorant = GetIccTag(profile, signature);
            for (var i = 0; i < 3; i++)
            {
                sum[i] += BinaryPrimitives.ReadInt32BigEndian(colorant[(8 + (4 * i))..]);
            }
        }

        Assert.Equal([0x0000F6D6, 0x00010000, 0x0000D32D], sum);

        // Rec. ITU-R BT.709 as a parametricCurveType of function type 3: g = 1 / 0.45, a = 1 / 1.099, b = 0.099 / 1.099,
        // c = 1 / 4.5 and d = 0.081
        var curve = GetIccTag(profile, "rTRC");
        Assert.True(curve[..4].SequenceEqual("para"u8));
        Assert.Equal(3, BinaryPrimitives.ReadUInt16BigEndian(curve[8..]));
        AssertNumbers(curve[12..], 0.00001, 1 / 0.45, 1 / 1.099, 0.099 / 1.099, 1 / 4.5, 0.081);
    }

    [Fact]
    public void PqWithANonStandardWhitePointIsNotSupported()
    {
        // Neither code points nor a parametric curve of an ICC profile describe it
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(JpegXlTestFiles.PqWithWhitePointE));
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(JpegXlTestFiles.PqWithWhitePointE));
    }

    [Fact]
    public void FloatingPointSamplesAreKeptAsTheyAreStored()
    {
        // Values outside [0, 1] are kept: the image is in the color encoding of the file (sRGB), not clamped
        var info = Image.Identify(JpegXlTestFiles.Float32);
        Assert.Equal((PixelFormat.RgbaFloat, ImageColorModel.Rgb, 32), (info.PixelFormat, info.ColorModel, info.BitsPerComponent));

        using var image = Image.Load(JpegXlTestFiles.Float32);
        Assert.Equal(PixelFormat.RgbaFloat, image.PixelFormat);
        Assert.Null(image.Metadata.IccProfile);
        Assert.Equal(ColorTransferFunction.Srgb, image.Metadata.TransferFunction);
        Assert.Equal([0f, 0.5f, 1f, 1f, -0.25f, 2.5f, 0.001f, 1f, 100f, -3f, 0.75f, 1f, 1f, 1f, 1f, 1f], GetFloatSamples(image));
    }

    [Fact]
    public void HalfPrecisionSamplesAreLoadedAsHalfPrecisionPixels()
    {
        var info = Image.Identify(JpegXlTestFiles.HalfFloat);
        Assert.Equal((PixelFormat.RgbaHalf, 16), (info.PixelFormat, info.BitsPerComponent));

        using var image = Image.Load(JpegXlTestFiles.HalfFloat);
        Assert.Equal(PixelFormat.RgbaHalf, image.PixelFormat);
        var smallest = BitConverter.UInt16BitsToHalf(1);
        Half[] expected =
        [
            Half.One, Half.One, Half.One, Half.One, (Half)5, (Half)5, (Half)5, Half.One, (Half)5, (Half)5, (Half)5, Half.One,
            Half.NegativeOne, Half.NegativeOne, Half.NegativeOne, Half.One, Half.NegativeOne, Half.NegativeOne, Half.NegativeOne, Half.One, smallest, smallest, smallest, Half.One,
        ];
        Assert.Equal(expected, GetHalfSamples(image));
    }

    [Fact]
    public void IntegerSamplesOfMoreThan16BitsAreLoadedAsSinglePrecisionNumbers()
    {
        // A sample of up to 24 bits divided by the largest value goes back to itself: no precision is lost
        var info = Image.Identify(JpegXlTestFiles.Integer24Bit);
        Assert.Equal((PixelFormat.RgbaFloat, 24), (info.PixelFormat, info.BitsPerComponent));

        using var image = Image.Load(JpegXlTestFiles.Integer24Bit);
        Assert.Equal(PixelFormat.RgbaFloat, image.PixelFormat);
        const double Max = (1 << 24) - 1;
        var samples = GetFloatSamples(image);
        int[] columns = [1, 8388609, 16777215];
        for (var i = 0; i < samples.Length; i++)
        {
            var expected = i % 4 == 3 ? Max : columns[(i / 4) % 3];
            Assert.Equal(expected, Math.Round(samples[i] * Max, MidpointRounding.AwayFromZero));
        }
    }

    [Fact]
    public void IntegerSamplesOfMoreThan24BitsAreNotSupported()
    {
        // A single-precision number cannot hold them
        Assert.Equal("samples of more than 24 bits", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(JpegXlTestFiles.Integer25Bit)).Feature);
        Assert.Equal("samples of more than 24 bits", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(JpegXlTestFiles.Integer25Bit)).Feature);
    }

    [Fact]
    public void CmykIsOnlyLoadedWithAConversion()
    {
        // Inks in the color channels and in the black channel: identified as they are, rejected by a load without a conversion
        var file = JpegXlTestFiles.CmykWithAlpha;
        var info = Image.Identify(file);
        Assert.Equal((PixelFormat.Rgba32, ImageColorModel.Cmyk, 8, true), (info.PixelFormat, info.ColorModel, info.BitsPerComponent, info.MayHaveTransparency));
        Assert.Equal("CMYK", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(file)).Feature);
        Assert.Equal("CMYK without color profile", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(file, new ImageDecodeOptions { CmykConversion = new CmykConversionOptions { AssumedSourceProfile = null } })).Feature);

        // The inks (255 is no ink in JPEG XL, 0 in ICC) go through the conversion of the options, the alpha is copied, and
        // the image is labelled with the destination profile
        var conversion = new CmykConversionOptions();
        using var image = Image.Load(file, new ImageDecodeOptions { CmykConversion = conversion });
        Assert.Equal(PixelFormat.Rgba32, image.PixelFormat);
        Assert.Equal(conversion.DestinationProfile.Data.ToArray(), image.Metadata.IccProfile!.Data.ToArray());
        byte[][] samples = [[255, 255, 255, 255, 255], [0, 255, 255, 255, 128], [255, 0, 255, 255, 255], [255, 255, 0, 255, 0], [255, 255, 255, 0, 255], [245, 195, 135, 55, 200]];
        var inks = samples.SelectMany(pixel => pixel[..4].Select(sample => (byte)(255 - sample))).ToArray();
        var colors = new byte[samples.Length * 3];
        IccColorTransform.Create(conversion.AssumedSourceProfile!, conversion.DestinationProfile, conversion.Transform).Convert(inks, colors);
        var expected = new byte[samples.Length * 4];
        for (var i = 0; i < samples.Length; i++)
        {
            colors.AsSpan(i * 3, 3).CopyTo(expected.AsSpan(i * 4));
            expected[(i * 4) + 3] = samples[i][4];
        }

        var actual = new byte[expected.Length];
        image.Frames[0].CopyPixelBytesTo(actual);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ManyTypeCommandsOfAnIccProfileDoNotGrowTheStack()
    {
        // Each type command writes 8 bytes. The commands cost nothing in an entropy-coded stream, so a file can contain a
        // lot of them: the decoder must not use stack space for each one
        const int CommandCount = 200_000;
        const int OutputSize = JpegXlIccDecoder.HeaderSize + (CommandCount * 8);
        var encoded = new List<byte>();
        WriteVarInt(encoded, OutputSize);
        WriteVarInt(encoded, 1 + CommandCount);
        encoded.Add(0); // No tag list
        encoded.AddRange(Enumerable.Repeat((byte)16, CommandCount)); // The "XYZ " type
        encoded.AddRange(new byte[JpegXlIccDecoder.HeaderSize]); // The header is the prediction
        var data = encoded.ToArray();

        byte[]? profile = null;
        Exception? exception = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    profile = JpegXlIccDecoder.Unpredict(data, new JpegXlBitReader(), OutputSize, new ImageResourceLimits());
                }
                catch (Exception ex)
                {
                    exception = ex;
                }
            },
            maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.Null(exception);
        Assert.NotNull(profile);
        Assert.HasCount(OutputSize, profile);
        Assert.Equal("XYZ \0\0\0\0"u8.ToArray(), profile[JpegXlIccDecoder.HeaderSize..(JpegXlIccDecoder.HeaderSize + 8)]);
        Assert.Equal("XYZ \0\0\0\0"u8.ToArray(), profile[^8..]);

        static void WriteVarInt(List<byte> output, int value)
        {
            while (value >= 0x80)
            {
                output.Add((byte)(value | 0x80));
                value >>= 7;
            }

            output.Add((byte)value);
        }
    }

    /// <summary>
    /// The encoding of a profile is at most 65,536 bytes longer than the profile: an encoding longer than that plus the
    /// metadata limit fails at this bound, whatever size it declares, instead of decoding all of it. The stream here stops
    /// shortly after the bound, so a decoder that read on would find it truncated.
    /// </summary>
    [Fact]
    public void AnIccProfileLargerThanTheLimitFailsBeforeItsWholeEncodingIsDecoded()
    {
        const int MaxLength = 1000;
        const int EncodedSize = 200_000;
        const int OutputSize = 150_000;
        const int WrittenSize = MaxLength + 65536 + 1000;
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(AnIccProfileLargerThanTheLimitFailsBeforeItsWholeEncodingIsDecoded));
        var encoded = new byte[WrittenSize];
        encoded[0] = (OutputSize & 0x7F) | 0x80;
        encoded[1] = ((OutputSize >> 7) & 0x7F) | 0x80;
        encoded[2] = OutputSize >> 14;
        encoded[3] = 0; // No command
        for (var i = 4; i < encoded.Length; i++)
        {
            encoded[i] = (byte)i;
        }

        using var writer = new LsbBitWriter(scope);
        writer.WriteU64(EncodedSize);
        using (var stream = new JpegXlEntropyEncoder(JpegXlIccDecoder.ContextCount, new JpegXlHybridUintConfig(8, 0, 0), scope))
        {
            byte previous = 0;
            byte beforePrevious = 0;
            for (var i = 0; i < encoded.Length; i++)
            {
                stream.Add(JpegXlIccDecoder.GetContext(i, previous, beforePrevious), encoded[i]);
                beforePrevious = previous;
                previous = encoded[i];
            }

            stream.Write(writer);
        }

        writer.Finish();
        var data = writer.WrittenSpan.ToArray();
        var limits = new ImageResourceLimits { MaxMetadataBytes = MaxLength };
        var exception = Assert.Throws<ImageResourceLimitException>(() => JpegXlIccDecoder.Read(new JpegXlBitReader(data, 0, data.Length), scope, MaxLength, limits));
        Assert.Equal(ImageResourceLimitKind.MetadataBytes, exception.Kind);
    }

    private static ReadOnlySpan<byte> GetIccTag(IccProfile profile, string signature)
    {
        var data = profile.Data.Span;
        var count = BinaryPrimitives.ReadInt32BigEndian(data[128..]);
        for (var i = 0; i < count; i++)
        {
            var entry = data.Slice(132 + (12 * i), 12);
            if (entry[..4].SequenceEqual(Encoding.ASCII.GetBytes(signature)))
                return data.Slice(BinaryPrimitives.ReadInt32BigEndian(entry[4..]), BinaryPrimitives.ReadInt32BigEndian(entry[8..]));
        }

        throw new InvalidOperationException($"Tag '{signature}' not found.");
    }

    /// <summary>Compares s15Fixed16 numbers with their expected values.</summary>
    private static void AssertNumbers(ReadOnlySpan<byte> data, double tolerance, params ReadOnlySpan<double> expected)
    {
        for (var i = 0; i < expected.Length; i++)
        {
            var actual = BinaryPrimitives.ReadInt32BigEndian(data[(4 * i)..]) / 65536.0;
            Assert.True(Math.Abs(actual - expected[i]) <= tolerance + (0.5 / 65536), $"number {i}: expected {expected[i]}, got {actual}");
        }
    }

    // The properties that the learned trees of libjxl test most, and the predictors of their leaves
    private const int LearnedTreeProperties = -2;
    private const int GradientOrWeighted = -2;

    private static readonly int[] LearnedProperties = [2, 3, 4, 5, 6, 7, 9, 10, 11, 12, 13, 14, 15];

    // The properties of the trees that are evaluated in groups of leaves, whatever their number of leaves
    private static readonly int[] GroupedProperties = [2, 3, 9, 10, 11, 12, 13, 14, 15];

    public static TheoryData<int> ModularTreeSeeds
    {
        get
        {
            var data = new TheoryData<int>();
            for (var seed = 0; seed < 170; seed++)
            {
                data.Add(seed);
            }

            return data;
        }
    }

    /// <summary>
    /// A Modular sub-bitstream whose tree is drawn at random (the first 14 seeds: one leaf with each predictor; the next 14:
    /// decisions on one property, 2 to 15; from 60: decisions on the property of the weighted predictor and leaves that all
    /// use it, the tree of most lossless files; from 84: decisions on the properties of the neighbors and of the weighted
    /// predictor, as in learned trees, with leaves that use the gradient or the weighted predictor from 102; from 120:
    /// trees of hundreds of leaves on the properties 9 to 15, and 2 and 3 for half of them, on large channels; from 140:
    /// large channels with flat areas, where most of the tokens are zero and the leaves have no offset; ANS for the even
    /// seeds) is decoded like a transcription of the section H.3 of the standard does: every sample computes the
    /// properties, walks the tree and predicts from its neighbors, at the edges of channels of 1 to 139 samples, with the
    /// previous channels of the same size as the source of the properties from 16 on.
    /// </summary>
    [Theory]
    [MemberData(nameof(ModularTreeSeeds))]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ModularSamplesFollowTheirTree(int seed)
    {
        const int StreamIndex = 5;
        var random = new Random(seed);
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(ModularSamplesFollowTheirTree));
        var sizes = new (int Width, int Height, int Shift)[random.Next(1, 5)];
        var width = seed % 3 == 0 ? random.Next(1, 4) : random.Next(1, 41);
        var height = seed % 5 == 0 ? random.Next(1, 4) : random.Next(1, 41);
        var isFlat = seed >= 140;
        if (seed >= 120)
        {
            width = random.Next(80, 140);
            height = random.Next(80, 140);
        }

        for (var i = 0; i < sizes.Length; i++)
        {
            // The number of nodes of a tree is limited by the number of samples: a large tree needs a large channel
            sizes[i] = random.Next(4) == 0 && (seed < 120 || i > 0) ? (random.Next(1, 9), random.Next(1, 9), random.Next(2)) : (width, height, 0);
        }

        // The tree, in breadth-first order: (property, value, left, right) for a decision, (-1, offset, context, predictor, multiplier) for a leaf
        var nodes = new List<JpegXlMaTreeNode>();
        if (seed < JpegXlMaTree.PredictorCount)
        {
            nodes.Add(new JpegXlMaTreeNode { Property = -1, ValueOrOffset = random.Next(-3, 4), RightOrPredictor = seed, Multiplier = 1 });
        }
        else
        {
            // Then trees whose decisions all test the same property, of the sample and its neighbors, then any
            var isWeightedTable = seed is >= 60 and < 84;
            var isLearnedTree = seed >= 84;
            var onlyProperty = isWeightedTable ? JpegXlMaTree.WeightedProperty : isLearnedTree ? LearnedTreeProperties : seed < JpegXlMaTree.PredictorCount + 14 ? seed - JpegXlMaTree.PredictorCount + 2 : -1;
            var onlyPredictor = isWeightedTable ? 6 : seed >= 102 ? GradientOrWeighted : -1;
            if (seed >= 120)
            {
                // Half of the trees do not test the position of the sample
                var properties = GroupedProperties.AsSpan(seed % 4 < 2 ? 0 : 2).ToArray();
                if (seed % 10 == 0)
                {
                    properties = [JpegXlMaTree.WeightedProperty];
                }

                BuildTree(random, nodes, sizes.Length, LearnedTreeProperties, seed < 130 ? 6 : GradientOrWeighted, properties, maxDepth: seed is 140 or 141 ? 0 : isFlat && seed < 155 ? random.Next(1, 4) : 10, leafOdds: 12);
            }
            else
            {
                BuildTree(random, nodes, sizes.Length, onlyProperty, onlyPredictor, LearnedProperties, maxDepth: 6, leafOdds: 4);
            }
        }

        var leafCount = 0;
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].IsLeaf)
            {
                var node = nodes[i];
                node.LeftOrContext = leafCount++;
                if (isFlat)
                {
                    node.ValueOrOffset = 0;
                    if (seed % 10 < 5)
                    {
                        node.RightOrPredictor = 6;
                    }
                }

                nodes[i] = node;
            }
        }

        // The samples: the reference decoder draws the residual of each sample and records the token it reads
        var tokens = new List<(int Context, uint Token)>();
        var expected = new int[sizes.Length][];
        for (var c = 0; c < sizes.Length; c++)
        {
            expected[c] = DecodeReferenceChannel(c);
        }

        using var writer = new LsbBitWriter(scope);
        JpegXlModularEncoder.WriteHeader(writer);
        using (var tree = new JpegXlEntropyEncoder(JpegXlMaTree.TreeContextCount, new JpegXlHybridUintConfig(4, 0, 0), scope))
        {
            foreach (var node in nodes)
            {
                if (node.IsLeaf)
                {
                    var multiplierLog = System.Numerics.BitOperations.TrailingZeroCount(node.Multiplier);
                    tree.Add(1, 0);
                    tree.Add(2, (uint)node.RightOrPredictor);
                    tree.Add(3, Pack(node.ValueOrOffset));
                    tree.Add(4, (uint)multiplierLog);
                    tree.Add(5, (uint)((node.Multiplier >> multiplierLog) - 1));
                }
                else
                {
                    tree.Add(1, (uint)node.Property + 1);
                    tree.Add(0, Pack(node.ValueOrOffset));
                }
            }

            tree.Write(writer);
        }

        using (var samples = new JpegXlEntropyEncoder(leafCount, new JpegXlHybridUintConfig(4, 1, 0), scope, seed % 2 == 0 ? JpegXlEntropyCoding.Ans : JpegXlEntropyCoding.PrefixCodes))
        {
            foreach (var (context, token) in tokens)
            {
                samples.Add(context, token);
            }

            samples.Write(writer);
        }

        writer.Finish();
        var data = writer.WrittenSpan.ToArray();
        using var image = new JpegXlModularImage(8);
        foreach (var (channelWidth, channelHeight, shift) in sizes)
        {
            image.AddChannel(channelWidth, channelHeight, shift, 0);
        }

        var reader = new JpegXlBitReader(data, 0, data.Length);
        JpegXlModularDecoder.Decode(reader, image, StreamIndex, globalTree: null, int.MaxValue, undoTransforms: false, new WorkBudget(), scope, TestContext.Current.CancellationToken);
        reader.EnsureNotOverrun();
        for (var c = 0; c < sizes.Length; c++)
        {
            Assert.Equal(expected[c], image.Channels[c].Samples.ToArray());
        }

        static uint Pack(int value) => value >= 0 ? (uint)value * 2 : ((uint)-value * 2) - 1;

        int[] DecodeReferenceChannel(int channelIndex)
        {
            var (w, h, shift) = sizes[channelIndex];
            var samples = new int[w * h];
            var references = new List<int>();
            for (var i = channelIndex - 1; i >= 0; i--)
            {
                if (sizes[i] == sizes[channelIndex])
                {
                    references.Add(i);
                }
            }

            var properties = new int[16 + (4 * 64)];
            properties[0] = channelIndex;
            properties[1] = StreamIndex;
            using var weighted = new JpegXlWeightedPredictor(JpegXlWeightedPredictorHeader.Default, w, scope);
            for (var y = 0; y < h; y++)
            {
                properties[2] = y;
                properties[9] = 0;
                for (var x = 0; x < w; x++)
                {
                    long Get(int column, int row) => samples[(row * w) + column];
                    long left = x > 0 ? Get(x - 1, y) : y > 0 ? Get(x, y - 1) : 0;
                    long top = y > 0 ? Get(x, y - 1) : left;
                    long topLeft = x > 0 && y > 0 ? Get(x - 1, y - 1) : left;
                    long topRight = x + 1 < w && y > 0 ? Get(x + 1, y - 1) : top;
                    long leftLeft = x > 1 ? Get(x - 2, y) : left;
                    long topTop = y > 1 ? Get(x, y - 2) : top;
                    long topRightRight = x + 2 < w && y > 0 ? Get(x + 2, y - 1) : topRight;
                    var weightedPrediction = weighted.Predict(x, y, top, left, topRight, topLeft, topTop, out var weightedProperty);
                    properties[3] = x;
                    properties[4] = (int)Math.Abs(top);
                    properties[5] = (int)Math.Abs(left);
                    properties[6] = (int)top;
                    properties[7] = (int)left;
                    properties[8] = (int)(left - properties[9]);
                    properties[9] = (int)(left + top - topLeft);
                    properties[10] = (int)(left - topLeft);
                    properties[11] = (int)(topLeft - top);
                    properties[12] = (int)(top - topRight);
                    properties[13] = (int)(top - topTop);
                    properties[14] = (int)(left - leftLeft);
                    properties[15] = weightedProperty;
                    for (var i = 0; i < references.Count; i++)
                    {
                        var other = expected[references[i]];
                        long value = other[(y * w) + x];
                        long otherLeft = x > 0 ? other[(y * w) + x - 1] : 0;
                        long otherTop = y > 0 ? other[((y - 1) * w) + x] : otherLeft;
                        long otherTopLeft = x > 0 && y > 0 ? other[((y - 1) * w) + x - 1] : otherLeft;
                        long predicted = JpegXlModularTransform.ClampedGradient((int)otherLeft, (int)otherTop, (int)otherTopLeft);
                        properties[16 + (i * 4)] = (int)Math.Abs(value);
                        properties[17 + (i * 4)] = (int)value;
                        properties[18 + (i * 4)] = (int)Math.Abs(value - predicted);
                        properties[19 + (i * 4)] = (int)(value - predicted);
                    }

                    var index = 0;
                    while (!nodes[index].IsLeaf)
                    {
                        index = properties[nodes[index].Property] > nodes[index].ValueOrOffset ? nodes[index].LeftOrContext : nodes[index].RightOrPredictor;
                    }

                    var leaf = nodes[index];
                    var token = random.Next(8) == 0 ? (uint)random.Next(1 << 12) : (uint)random.Next(24);
                    if (isFlat && (y + (x / 40)) % 16 != 0)
                    {
                        token = random.Next(200) == 0 ? (uint)random.Next(1, 3) : 0;
                    }

                    tokens.Add((leaf.LeftOrContext, token));
                    var guess = leaf.ValueOrOffset + JpegXlModularTransform.Predict(leaf.RightOrPredictor, left, top, topTop, topLeft, topRight, leftLeft, topRightRight, weightedPrediction);
                    var sample = (int)(((long)JpegXlBitReader.UnpackSigned(token) * leaf.Multiplier) + guess);
                    samples[(y * w) + x] = sample;
                    weighted.Update(sample, x, y);
                }
            }

            return samples;
        }

        static void BuildTree(Random random, List<JpegXlMaTreeNode> nodes, int channelCount, int onlyProperty, int onlyPredictor, int[] learnedProperties, int maxDepth, int leafOdds)
        {
            // Breadth first: each queued node keeps the range of values its ancestors leave to each property
            var queue = new Queue<(int Index, int Depth, Dictionary<int, (int Low, int High)> Ranges)>();
            nodes.Add(default);
            queue.Enqueue((0, 0, []));
            while (queue.TryDequeue(out var item))
            {
                var property = onlyProperty >= 0 ? onlyProperty : onlyProperty == LearnedTreeProperties ? learnedProperties[random.Next(learnedProperties.Length)] : random.Next(4) switch
                {
                    0 => random.Next(16),
                    1 => 16 + random.Next(4 * channelCount),
                    _ => random.Next(2, 16),
                };
                var (low, high) = item.Ranges.GetValueOrDefault(property, (-20, 20));
                if (item.Depth >= maxDepth || random.Next(leafOdds) == 0 || low >= high)
                {
                    var multiplierLog = random.Next(3) == 0 ? random.Next(3) : 0;
                    var multiplier = random.Next(3) == 0 ? (random.Next(3) + 1) << multiplierLog : 1;
                    nodes[item.Index] = new JpegXlMaTreeNode { Property = -1, ValueOrOffset = random.Next(-5, 6), RightOrPredictor = onlyPredictor >= 0 ? onlyPredictor : onlyPredictor == GradientOrWeighted ? 5 + random.Next(2) : random.Next(JpegXlMaTree.PredictorCount), Multiplier = multiplier };
                    continue;
                }

                // The left child takes the values above the split, the right one the others
                var value = random.Next(low, high);
                var left = nodes.Count;
                nodes.Add(default);
                nodes.Add(default);
                nodes[item.Index] = new JpegXlMaTreeNode { Property = property, ValueOrOffset = value, LeftOrContext = left, RightOrPredictor = left + 1, Multiplier = 1 };
                var leftRanges = new Dictionary<int, (int Low, int High)>(item.Ranges) { [property] = (value + 1, high) };
                var rightRanges = new Dictionary<int, (int Low, int High)>(item.Ranges) { [property] = (low, value) };
                queue.Enqueue((left, item.Depth + 1, leftRanges));
                queue.Enqueue((left + 1, item.Depth + 1, rightRanges));
            }
        }
    }

    public static TheoryData<long, int, bool> ModularTreeNodeLimits => new()
    {
        // The limit of a local tree is 1024 plus the samples of the channels; a tree has an odd number of nodes
        { 1025, 1025, true },
        { 1025, 1027, false },
        { 1026, 1027, true },
        { 1026, 1029, false },
        { 0, 1, true },
        { 0, 3, false },
        { 2, 3, true },
        { 2, 5, false },
    };

    /// <summary>
    /// Like libjxl and jxl-oxide, the decoder reads a node while the nodes already read are not more than the limit: a tree
    /// may have one node more than the limit. The trees are valid combs (each decision splits the values its parent leaves on
    /// its right), far from the height limit, so only the node count can reject them.
    /// </summary>
    [Theory]
    [MemberData(nameof(ModularTreeNodeLimits))]
    public void ModularTreeNodeCountIsLimited(long maxNodeCount, int nodeCount, bool isAccepted)
    {
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(ModularTreeNodeCountIsLimited));
        var decisionCount = nodeCount / 2;
        var leafCount = decisionCount + 1;
        using var writer = new LsbBitWriter(scope);
        using (var tree = new JpegXlEntropyEncoder(JpegXlMaTree.TreeContextCount, new JpegXlHybridUintConfig(4, 0, 0), scope))
        {
            // Breadth-first order: each decision is followed by its left leaf and by the next decision, the last one by two leaves
            for (var i = 0; i < decisionCount; i++)
            {
                if (i > 0)
                {
                    AddLeaf(tree);
                }

                tree.Add(1, 2 + 1);
                tree.Add(0, (uint)(2 * i) + 1);
            }

            AddLeaf(tree);
            if (decisionCount > 0)
            {
                AddLeaf(tree);
            }

            tree.Write(writer);
        }

        using (var samples = new JpegXlEntropyEncoder(leafCount, new JpegXlHybridUintConfig(4, 1, 0), scope))
        {
            samples.Add(0, 0);
            samples.Write(writer);
        }

        writer.Finish();
        var data = writer.WrittenSpan.ToArray();
        var reader = new JpegXlBitReader(data, 0, data.Length);
        if (isAccepted)
        {
            using var tree = JpegXlMaTree.Read(reader, scope, maxNodeCount);
            reader.EnsureNotOverrun();
            Assert.Equal(nodeCount, tree.NodeCount);
            Assert.Equal(leafCount, tree.LeafCount);
        }
        else
        {
            var exception = Assert.Throws<InvalidImageContentException>(() => JpegXlMaTree.Read(reader, scope, maxNodeCount).Dispose());
            Assert.Contains("more nodes than its image allows", exception.Message, StringComparison.Ordinal);
        }

        static void AddLeaf(JpegXlEntropyEncoder tree)
        {
            tree.Add(1, 0);
            tree.Add(2, 0);
            tree.Add(3, 0);
            tree.Add(4, 0);
            tree.Add(5, 0);
        }
    }

    /// <summary>
    /// The restoration filters run as a pipeline over rings of rows; the result is the one of each filter applied to the
    /// whole frame after the previous one, computed here sample by sample from section J of the standard: every combination
    /// of filters, default and custom parameters, frames of one sample (mirrored several times) to several blocks, blocks
    /// the edge-preserving filter leaves, rows with padding after them, and frames split in bands of rows filtered at the
    /// same time, down to bands of one row that read the rows of several bands around them.
    /// </summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void RestorationFiltersMatchTheFiltersAppliedToTheWholeFrame()
    {
        var random = new Random(186);
        var bandRandom = new Random(187);
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(RestorationFiltersMatchTheFiltersAppliedToTheWholeFrame));
        for (var round = 0; round < 600; round++)
        {
            var width = round < 120 ? 1 + (round % 12) : random.Next(1, 180);
            var height = round < 120 ? 1 + (round / 12) : random.Next(1, 45);
            var isGaborEnabled = round % 5 != 4;
            var iterations = round % 4;
            var filter = CreateRestorationFilter(scope, random, isGaborEnabled, iterations, isCustom: round % 3 == 2);
            var stride = width + random.Next(3);
            var blocksWide = (width + 7) / 8;
            var inverseSigma = new float[blocksWide * ((height + 7) / 8)];
            for (var i = 0; i < inverseSigma.Length; i++)
            {
                // Most blocks are filtered, or most are left: the runs of filtered blocks are then short and far apart
                var isLeft = round % 7 < 3 ? random.Next(6) != 0 : random.Next(6) == 0;
                inverseSigma[i] = isLeft ? -4f : (float)(-0.01 - (random.NextDouble() * 3.8));
            }

            var input = new float[3][];
            for (var c = 0; c < 3; c++)
            {
                input[c] = new float[stride * height];
                for (var i = 0; i < input[c].Length; i++)
                {
                    input[c][i] = (round % 4) switch
                    {
                        0 => 0.25f,
                        1 => (float)random.NextDouble() * 1e-3f,
                        2 => random.Next(4) == 0 ? -0f : (float)((random.NextDouble() - 0.5) * 1e3),
                        _ => (float)random.NextDouble(),
                    };
                }
            }

            var expected = FilterWholeFrames(input, stride, width, height, filter, isGaborEnabled, iterations, inverseSigma, blocksWide);
            var bands = round % 3 == 0 ? 1 : bandRandom.Next(2, height + 2);
            var planes = new Av1PooledArray<float>[3];
            try
            {
                for (var c = 0; c < 3; c++)
                {
                    planes[c] = Av1PooledArray<float>.Rent(scope, input[c].Length, clear: false);
                    input[c].CopyTo(planes[c].Span);
                }

                if (round % 2 == 0 && isGaborEnabled)
                {
                    // The Modular frames apply the two filters one after the other
                    JpegXlRestorationFilters.ApplyGaborish(planes, stride, width, height, filter, bands, scope, TestContext.Current.CancellationToken);
                    JpegXlRestorationFilters.ApplyEdgePreservingFilter(planes, stride, width, height, filter, inverseSigma, blocksWide, bands, scope, TestContext.Current.CancellationToken);
                }
                else
                {
                    JpegXlRestorationFilters.Apply(planes, stride, width, height, filter, inverseSigma, blocksWide, bands, scope, TestContext.Current.CancellationToken);
                }

                for (var c = 0; c < 3; c++)
                {
                    Assert.Equal(Array.ConvertAll(expected[c], BitConverter.SingleToInt32Bits), Array.ConvertAll(planes[c].Span[..input[c].Length].ToArray(), BitConverter.SingleToInt32Bits));
                }
            }
            finally
            {
                foreach (var plane in planes)
                {
                    plane?.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// The rows of a frame that is only shown are filtered from the few rows of groups that are kept: they are the rows of the
    /// filters applied to the whole frame, whatever the parts they are filtered in, across the rows of groups that replace
    /// each other, and at the first and last rows of the frame.
    /// </summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void RowsFilteredFromRowsOfGroupsAreTheOnesOfTheWholeFrame()
    {
        var random = new Random(188);
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(RowsFilteredFromRowsOfGroupsAreTheOnesOfTheWholeFrame));
        int[] heights = [600, 513, 519, 768, 1024, 1027];
        int[] reaches = [0, 2, 3, 6];
        for (var round = 0; round < 48; round++)
        {
            var width = random.Next(1, 120);
            var height = heights[round % heights.Length];
            var isGaborEnabled = round % 5 != 4;
            var iterations = random.Next(4);
            var filter = CreateRestorationFilter(scope, random, isGaborEnabled, iterations, isCustom: round % 4 == 2);
            var blocksWide = (width + 7) / 8;
            var inverseSigma = new float[blocksWide * ((height + 7) / 8)];
            for (var i = 0; i < inverseSigma.Length; i++)
            {
                inverseSigma[i] = random.Next(4) == 0 ? -4f : (float)(-0.01 - (random.NextDouble() * 3.8));
            }

            var reach = JpegXlRestorationFilters.GetReach(filter);
            Assert.Equal((isGaborEnabled ? 1 : 0) + reaches[iterations], reach);

            var whole = new Av1PooledArray<float>[3];
            try
            {
                using var planes = new JpegXlRowPlanes((width + 7) & ~7, 2, scope);
                var input = new float[3][];
                for (var c = 0; c < 3; c++)
                {
                    input[c] = new float[width * height];
                    foreach (ref var value in input[c].AsSpan())
                    {
                        value = (float)random.NextDouble();
                    }

                    whole[c] = Av1PooledArray<float>.Rent(scope, input[c].Length, clear: false);
                    input[c].CopyTo(whole[c].Span);
                }

                JpegXlRestorationFilters.Apply(whole, width, width, height, filter, inverseSigma, blocksWide, bands: 1, scope, TestContext.Current.CancellationToken);

                var memory = new float[JpegXlRestorationFilters.GetMemoryLength(filter, width)];
                var rows = new float[3 * width];
                var next = 0;
                for (var groupRow = 0; groupRow * 256 < height; groupRow++)
                {
                    var groupEnd = Math.Min(height, (groupRow + 1) * 256);
                    for (var c = 0; c < 3; c++)
                    {
                        // The padding and the rows after the frame are not read
                        var samples = planes.GetGroupRow(c, groupRow);
                        samples.Fill(float.NaN);
                        for (var y = groupRow * 256; y < groupEnd; y++)
                        {
                            input[c].AsSpan(y * width, width).CopyTo(samples[((y - (groupRow * 256)) * planes.Stride)..]);
                        }
                    }

                    var bandEnd = groupEnd == height ? height : groupEnd - reach;
                    while (next < bandEnd)
                    {
                        var end = Math.Min(bandEnd, next + random.Next(1, 90));
                        JpegXlRestorationFilters.ApplyToRows(planes, width, height, filter, inverseSigma, blocksWide, next, end, memory, rows, AssertRow, TestContext.Current.CancellationToken);
                        Assert.Equal(end, next);
                    }
                }

                void AssertRow(int y, Span<float> first, Span<float> second, Span<float> third)
                {
                    Assert.Equal(next, y);
                    next++;
                    AssertSamples(whole[0], y, first);
                    AssertSamples(whole[1], y, second);
                    AssertSamples(whole[2], y, third);
                }

                void AssertSamples(Av1PooledArray<float> expected, int y, Span<float> actual)
                    => Assert.Equal(Array.ConvertAll(expected.Span.Slice(y * width, width).ToArray(), BitConverter.SingleToInt32Bits), Array.ConvertAll(actual.ToArray(), BitConverter.SingleToInt32Bits));
            }
            finally
            {
                foreach (var plane in whole)
                {
                    plane?.Dispose();
                }
            }
        }
    }

    /// <summary>Reads the parameters of the restoration filters from a header that sets them, with random weights and scales when <paramref name="isCustom"/> is set.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static JpegXlRestorationFilter CreateRestorationFilter(AllocationScope scope, Random random, bool isGaborEnabled, int iterations, bool isCustom)
    {
        using var writer = new LsbBitWriter(scope);
        writer.WriteBool(false);
        writer.WriteBool(isGaborEnabled);
        if (isGaborEnabled)
        {
            writer.WriteBool(isCustom);
            if (isCustom)
            {
                for (var i = 0; i < 6; i++)
                {
                    writer.WriteF16((float)(random.NextDouble() * 0.3));
                }
            }
        }

        writer.WriteBits((uint)iterations, 2);
        if (iterations > 0)
        {
            writer.WriteBool(false);
            writer.WriteBool(isCustom);
            if (isCustom)
            {
                writer.WriteF16((float)(random.NextDouble() * 60));
                writer.WriteF16((float)(random.NextDouble() * 8));
                writer.WriteF16((float)(random.NextDouble() * 5));
                writer.WriteBits(0, 32);
            }

            writer.WriteBool(isCustom);
            if (isCustom)
            {
                writer.WriteF16(0.46f);
                writer.WriteF16((float)(random.NextDouble() * 2));
                writer.WriteF16((float)(random.NextDouble() * 10));
                writer.WriteF16((float)random.NextDouble());
            }
        }

        writer.WriteU64(0);
        writer.Finish();
        var data = writer.WrittenSpan.ToArray();
        return JpegXlRestorationFilter.Read(new JpegXlBitReader(data, 0, data.Length), isModular: false);
    }

    /// <summary>The Gabor-like filter, then each step of the edge-preserving filter, each on the whole frame: the result of the previous filter, mirrored at its edges.</summary>
    private static float[][] FilterWholeFrames(float[][] input, int stride, int width, int height, JpegXlRestorationFilter filter, bool isGaborEnabled, int iterations, float[] inverseSigma, int blocksWide)
    {
        var current = Array.ConvertAll(input, plane => (float[])plane.Clone());
        float At(int c, int x, int y) => current[c][(Mirror(y, height) * stride) + Mirror(x, width)];
        if (isGaborEnabled)
        {
            var next = Array.ConvertAll(current, plane => (float[])plane.Clone());
            for (var c = 0; c < 3; c++)
            {
                var side = filter.GaborWeights[c * 2];
                var corner = filter.GaborWeights[(c * 2) + 1];
                var scale = 1f / (1f + (4f * (side + corner)));
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        var sides = (At(c, x - 1, y) + At(c, x + 1, y)) + (At(c, x, y - 1) + At(c, x, y + 1));
                        var corners = (At(c, x - 1, y - 1) + At(c, x + 1, y - 1)) + (At(c, x - 1, y + 1) + At(c, x + 1, y + 1));
                        next[c][(y * stride) + x] = (corners * (corner * scale)) + ((sides * (side * scale)) + (At(c, x, y) * scale));
                    }
                }
            }

            current = next;
        }

        (int Y, int X)[] wide = [(-2, 0), (-1, -1), (-1, 0), (-1, 1), (0, -2), (0, -1), (0, 1), (0, 2), (1, -1), (1, 0), (1, 1), (2, 0)];
        (int Y, int X)[] cross = [(-1, 0), (0, -1), (0, 1), (1, 0)];
        (int Y, int X)[] patch = [(0, 0), (-1, 0), (0, -1), (1, 0), (0, 1)];
        int[] steps = iterations switch
        {
            0 => [],
            1 => [1],
            2 => [1, 2],
            _ => [0, 1, 2],
        };
        foreach (var step in steps)
        {
            var neighbors = step == 0 ? wide : cross;
            var compared = step == 2 ? patch[..1] : patch;
            var sigmaScale = step switch
            {
                0 => filter.EpfPass0SigmaScale * 1.65f,
                1 => 1.65f,
                _ => filter.EpfPass2SigmaScale * 1.65f,
            };
            var borderScale = sigmaScale * filter.EpfBorderSadMultiplier;
            var next = Array.ConvertAll(current, plane => (float[])plane.Clone());
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    // A block whose strength is under 0.3 is left as it is
                    var blockInverseSigma = inverseSigma[((y / 8) * blocksWide) + (x / 8)];
                    if (blockInverseSigma < -3.90524291751269967465540850526868f)
                        continue;

                    var scaledInverseSigma = blockInverseSigma * ((y % 8) is 0 or 7 || (x % 8) is 0 or 7 ? borderScale : sigmaScale);
                    var weightSum = 1f;
                    var sums = new[] { At(0, x, y), At(1, x, y), At(2, x, y) };
                    foreach (var neighbor in neighbors)
                    {
                        var distances = new float[3];
                        for (var c = 0; c < 3; c++)
                        {
                            foreach (var offset in compared)
                            {
                                distances[c] += MathF.Abs(At(c, x + offset.X, y + offset.Y) - At(c, x + offset.X + neighbor.X, y + offset.Y + neighbor.Y));
                            }
                        }

                        var distance = (distances[0] * filter.EpfChannelScale[0]) + (distances[1] * filter.EpfChannelScale[1]) + (distances[2] * filter.EpfChannelScale[2]);
                        var weight = (distance * scaledInverseSigma) + 1f;
                        if (weight > 0)
                        {
                            weightSum += weight;
                            for (var c = 0; c < 3; c++)
                            {
                                sums[c] += weight * At(c, x + neighbor.X, y + neighbor.Y);
                            }
                        }
                    }

                    var inverseWeight = 1f / weightSum;
                    for (var c = 0; c < 3; c++)
                    {
                        next[c][(y * stride) + x] = sums[c] * inverseWeight;
                    }
                }
            }

            current = next;
        }

        return current;

        static int Mirror(int position, int size)
        {
            while (position < 0 || position >= size)
            {
                position = position < 0 ? -position - 1 : (2 * size) - 1 - position;
            }

            return position;
        }
    }

    /// <summary>
    /// The weighted predictor gives the predictions and the property of a transcription of the section H.5.2 of the
    /// standard (four planes of sub-errors, every value computed as the text says), with the default parameters and with
    /// parameters read from a header, on samples that follow a texture, on random samples and on the extreme samples whose
    /// errors wrap the 32-bit sums.
    /// </summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(37, 3)]
    [InlineData(64, 4)]
    [InlineData(5, 5)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WeightedPredictorFollowsItsTranscription(int width, int seed)
    {
        var random = new Random(seed);
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(WeightedPredictorFollowsItsTranscription));
        var header = JpegXlWeightedPredictorHeader.Default;
        if (seed % 2 == 1)
        {
            using var writer = new LsbBitWriter(scope);
            writer.WriteBits(0, 1);
            for (var i = 0; i < 7; i++)
            {
                writer.WriteBits((uint)random.Next(32), 5);
            }

            for (var i = 0; i < 4; i++)
            {
                writer.WriteBits((uint)random.Next(16), 4);
            }

            writer.Finish();
            var data = writer.WrittenSpan.ToArray();
            header = JpegXlWeightedPredictorHeader.Read(new JpegXlBitReader(data, 0, data.Length));
        }

        var height = 40;
        var samples = new int[width * height];
        using var weighted = new JpegXlWeightedPredictor(header, width, scope);
        var reference = new WeightedPredictorTranscription(header, width);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                long Get(int column, int row) => samples[(row * width) + column];
                long left = x > 0 ? Get(x - 1, y) : y > 0 ? Get(x, y - 1) : 0;
                long top = y > 0 ? Get(x, y - 1) : left;
                long topLeft = x > 0 && y > 0 ? Get(x - 1, y - 1) : left;
                long topRight = x + 1 < width && y > 0 ? Get(x + 1, y - 1) : top;
                long topTop = y > 1 ? Get(x, y - 2) : top;
                var prediction = weighted.Predict(x, y, top, left, topRight, topLeft, topTop, out var property);
                var expected = reference.Predict(x, y, top, left, topRight, topLeft, topTop, out var expectedProperty);
                Assert.Equal((expected, expectedProperty), (prediction, property));

                // Rows 0 to 9 follow a texture, 10 to 19 are random, 20 to 29 are extreme, then random again
                var sample = (y / 10) switch
                {
                    0 => (int)Math.Clamp(prediction + random.Next(-6, 7), int.MinValue, int.MaxValue),
                    2 => random.Next(4) switch
                    {
                        0 => int.MinValue,
                        1 => int.MaxValue,
                        2 => -(1 << 30),
                        _ => 1 << 30,
                    },
                    _ => random.Next(-70000, 70000),
                };
                samples[(y * width) + x] = sample;
                weighted.Update(sample, x, y);
                reference.Update(sample, x, y);
            }
        }
    }

    /// <summary>
    /// The weighted predictor gives, a row at a time, the predictions and the property of the transcription of the section
    /// H.5.2 of the standard, on the samples of <see cref="WeightedPredictorFollowsItsTranscription"/>.
    /// </summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 3)]
    [InlineData(37, 4)]
    [InlineData(64, 5)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WeightedPredictorRowsFollowItsTranscription(int width, int seed)
    {
        var random = new Random(seed);
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(WeightedPredictorRowsFollowItsTranscription));
        var header = JpegXlWeightedPredictorHeader.Default;
        if (seed % 2 == 1)
        {
            using var writer = new LsbBitWriter(scope);
            writer.WriteBits(0, 1);
            for (var i = 0; i < 7; i++)
            {
                writer.WriteBits((uint)random.Next(32), 5);
            }

            for (var i = 0; i < 4; i++)
            {
                writer.WriteBits((uint)random.Next(16), 4);
            }

            writer.Finish();
            var data = writer.WrittenSpan.ToArray();
            header = JpegXlWeightedPredictorHeader.Read(new JpegXlBitReader(data, 0, data.Length));
        }

        var height = 40;
        var samples = new int[width * height];
        using var weighted = new JpegXlWeightedPredictor(header, width, scope);
        var sink = new TranscriptionSink(new WeightedPredictorTranscription(header, width), random, samples, width);
        for (var y = 0; y < height; y++)
        {
            sink.Y = y;
            var above = y > 0 ? samples.AsSpan((y - 1) * width, width) : default;
            var twoAbove = y > 1 ? samples.AsSpan((y - 2) * width, width) : above;
            weighted.PredictRow(y, above, twoAbove, ref sink);
        }

        Assert.Equal(width * height, sink.Count);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private struct TranscriptionSink(WeightedPredictorTranscription reference, Random random, int[] samples, int width) : JpegXlWeightedPredictor.IRowSink
    {
        public int Y { get; set; }

        public int Count { get; private set; }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        public int Next(int x, long prediction, int maxError)
        {
            var y = Y;
            var samples1 = samples;
            var width1 = width;
            long Get(int column, int row) => samples1[(row * width1) + column];
            long left = x > 0 ? Get(x - 1, y) : y > 0 ? Get(x, y - 1) : 0;
            long top = y > 0 ? Get(x, y - 1) : left;
            long topLeft = x > 0 && y > 0 ? Get(x - 1, y - 1) : left;
            long topRight = x + 1 < width && y > 0 ? Get(x + 1, y - 1) : top;
            long topTop = y > 1 ? Get(x, y - 2) : top;
            var expected = reference.Predict(x, y, top, left, topRight, topLeft, topTop, out var expectedProperty);
            Assert.Equal((expected, expectedProperty), (prediction, maxError));

            // Rows 0 to 9 follow a texture, 10 to 19 are random, 20 to 29 are extreme, then random again
            var sample = (y / 10) switch
            {
                0 => (int)Math.Clamp(prediction + random.Next(-6, 7), int.MinValue, int.MaxValue),
                2 => random.Next(4) switch
                {
                    0 => int.MinValue,
                    1 => int.MaxValue,
                    2 => -(1 << 30),
                    _ => 1 << 30,
                },
                _ => random.Next(-70000, 70000),
            };
            samples[(y * width) + x] = sample;
            reference.Update(sample, x, y);
            Count++;
            return sample;
        }
    }

    /// <summary>
    /// The gradient and the select predictors computed without a branch give the predictions of the predictors of
    /// <see cref="JpegXlModularTransform.Predict"/>, on random samples, on nearby samples and on the extreme 32-bit samples.
    /// </summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PredictorsWithoutBranchFollowThePredictors()
    {
        var random = new Random(7);
        int[] extremes = [int.MinValue, int.MinValue + 1, -1, 0, 1, int.MaxValue - 1, int.MaxValue];
        for (var i = 0; i < 100_000; i++)
        {
            long left;
            long top;
            long topLeft;
            switch (i % 3)
            {
                case 0:
                    left = random.Next(int.MinValue, int.MaxValue);
                    top = random.Next(int.MinValue, int.MaxValue);
                    topLeft = random.Next(int.MinValue, int.MaxValue);
                    break;
                case 1:
                    left = random.Next(-8, 8);
                    top = random.Next(-8, 8);
                    topLeft = random.Next(-8, 8);
                    break;
                default:
                    left = extremes[random.Next(extremes.Length)];
                    top = extremes[random.Next(extremes.Length)];
                    topLeft = extremes[random.Next(extremes.Length)];
                    break;
            }

            Assert.Equal(JpegXlModularTransform.Predict(5, left, top, 0, topLeft, 0, 0, 0, 0), JpegXlModularTransform.ClampedGradientWithoutBranch(left, top, topLeft));
            Assert.Equal(JpegXlModularTransform.Predict(4, left, top, 0, topLeft, 0, 0, 0, 0), JpegXlModularTransform.SelectWithoutBranch(left, top, topLeft));
        }
    }

    public static TheoryData<string> StillFiles =>
    [
        nameof(JpegXlTestFiles.Rgb),
        nameof(JpegXlTestFiles.RgbaContainer),
        nameof(JpegXlTestFiles.Gray16Container),
        nameof(JpegXlTestFiles.SplitCodestreamWithXmp),
        nameof(JpegXlTestFiles.SplitCodestreamWithCompressedXmp),
        nameof(JpegXlTestFiles.Oriented12Bit),
    ];

    /// <summary>
    /// Patches that each cover the whole of a 64x64 frame, stored in a few bytes, are read up to the area limit (16 times
    /// the frame plus 2^20 samples: 272 patches) and rejected beyond it, before they are blended.
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(272, false)]
    [InlineData(273, true)]
    [InlineData(8000, true)]
    public void PatchesThatCoverTooLargeAnAreaAreRejected(int patchCount, bool rejected)
    {
        const int Size = 64;
        Assert.Equal(272UL * Size * Size, (JpegXlPatchDictionary.MaxFrameCoverage * Size * Size) + JpegXlPatchDictionary.AreaAllowance);

        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(PatchesThatCoverTooLargeAnAreaAreRejected));
        using var writer = new LsbBitWriter(scope);
        using (var encoder = new JpegXlEntropyEncoder(10, new JpegXlHybridUintConfig(4, 0, 0), scope, JpegXlEntropyCoding.Ans))
        {
            // One source: the whole of reference frame 0, then its patches, all at the origin and without blending
            encoder.Add(0, 1);
            encoder.Add(1, 0);
            encoder.Add(3, 0);
            encoder.Add(3, 0);
            encoder.Add(2, Size - 1);
            encoder.Add(2, Size - 1);
            encoder.Add(7, (uint)patchCount - 1);
            for (var i = 0; i < patchCount; i++)
            {
                encoder.Add(i == 0 ? 4 : 6, 0);
                encoder.Add(i == 0 ? 4 : 6, 0);
                encoder.Add(5, JpegXlChannelBlending.ModeNone);
            }

            encoder.Write(writer);
        }

        writer.Finish();
        var data = writer.WrittenSpan.ToArray();
        var reader = new JpegXlBitReader(data, 0, data.Length);
        if (rejected)
        {
            var exception = Assert.Throws<InvalidImageContentException>(() => JpegXlPatchDictionary.Read(reader, Size, Size, extraChannelCount: 0, scope));
            Assert.Contains("too large an area", exception.Message, StringComparison.Ordinal);
        }
        else
        {
            using var patches = JpegXlPatchDictionary.Read(reader, Size, Size, extraChannelCount: 0, scope);
            reader.EnsureNotOverrun();
        }
    }

    /// <summary>
    /// A value of the patch dictionary may take no bit, so the number of sources (1024 plus a quarter of the area of the
    /// frame: 1028 for a 4x4 frame) and the number of patches (four times that: 4112) are bounded before they are read.
    /// </summary>
    [Theory]
    [InlineData(1028, 1, false)]
    [InlineData(1029, 1, true)]
    [InlineData(1, 4112, false)]
    [InlineData(1, 4113, true)]
    [InlineData(1028, 4, false)]
    [InlineData(1028, 5, true)]
    public void PatchDictionariesWithTooManyPatchesAreRejected(int sourceCount, int patchesPerSource, bool rejected)
    {
        const int Size = 4;
        var symbols = new List<(int Context, uint Value)> { (0, (uint)sourceCount) };
        for (var i = 0; i < sourceCount; i++)
        {
            // A 1x1 source at the origin of reference frame 0, then its patches, all at the origin and without blending
            symbols.AddRange([(1, 0), (3, 0), (3, 0), (2, 0), (2, 0), (7, (uint)patchesPerSource - 1)]);
            for (var j = 0; j < patchesPerSource; j++)
            {
                symbols.AddRange([(j == 0 ? 4 : 6, 0), (j == 0 ? 4 : 6, 0), (5, JpegXlChannelBlending.ModeNone)]);
            }
        }

        AssertPatchDictionary(Size, Size, symbols, rejected ? "too many patches" : null);
    }

    /// <summary>
    /// A 4x4 patch is inside its 16x8 frame: its position, the first one of its source or the previous one plus a signed
    /// offset, is not negative, and the patch ends at most at the edge of the frame.
    /// </summary>
    [Theory]
    [InlineData(12, 4, 0, 0, false)]
    [InlineData(13, 4, 0, 0, true)]
    [InlineData(12, 5, 0, 0, true)]
    [InlineData(0, 0, 12, 4, false)]
    [InlineData(0, 0, 13, 0, true)]
    [InlineData(0, 0, 0, 5, true)]
    [InlineData(0, 0, -1, 0, true)]
    [InlineData(0, 0, 0, -1, true)]
    public void PatchesOutsideTheirFrameAreRejected(int x, int y, int offsetX, int offsetY, bool rejected)
    {
        static uint PackSigned(int value) => value >= 0 ? (uint)value * 2 : ((uint)-value * 2) - 1;

        List<(int Context, uint Value)> symbols =
        [
            (0, 1), (1, 0), (3, 0), (3, 0), (2, 3), (2, 3), (7, 1),
            (4, (uint)x), (4, (uint)y), (5, JpegXlChannelBlending.ModeNone),
            (6, PackSigned(offsetX)), (6, PackSigned(offsetY)), (5, JpegXlChannelBlending.ModeNone),
        ];

        AssertPatchDictionary(16, 8, symbols, rejected ? "outside its frame" : null);
    }

    /// <summary>
    /// The position of a source in its reference frame and its size are below 2^30, so that the sums of the positions and
    /// sizes do not overflow.
    /// </summary>
    [Theory]
    [InlineData((1u << 30) - 1, 0u, 0u, 0u, null)]
    [InlineData(1u << 30, 0u, 0u, 0u, "position or a size that is too large")]
    [InlineData(0u, (1u << 30) - 1, 0u, 0u, null)]
    [InlineData(0u, 1u << 30, 0u, 0u, "position or a size that is too large")]
    [InlineData(0u, 0u, (1u << 30) - 1, 0u, "outside its frame")]
    [InlineData(0u, 0u, 1u << 30, 0u, "position or a size that is too large")]
    [InlineData(0u, 0u, 0u, (1u << 30) - 1, "outside its frame")]
    [InlineData(0u, 0u, 0u, 1u << 30, "position or a size that is too large")]
    public void PatchSourcesOfTooLargeAPositionOrSizeAreRejected(uint sourceX, uint sourceY, uint codedWidth, uint codedHeight, string? error)
    {
        List<(int Context, uint Value)> symbols =
        [
            (0, 1), (1, 0), (3, sourceX), (3, sourceY), (2, codedWidth), (2, codedHeight), (7, 0),
            (4, 0), (4, 0), (5, JpegXlChannelBlending.ModeNone),
        ];

        AssertPatchDictionary(64, 64, symbols, error);
    }

    private static void AssertPatchDictionary(int width, int height, List<(int Context, uint Value)> symbols, string? error)
    {
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(AssertPatchDictionary));
        using var writer = new LsbBitWriter(scope);
        using (var encoder = new JpegXlEntropyEncoder(10, new JpegXlHybridUintConfig(4, 0, 0), scope, JpegXlEntropyCoding.Ans))
        {
            foreach (var (context, value) in symbols)
            {
                encoder.Add(context, value);
            }

            encoder.Write(writer);
        }

        writer.Finish();
        var data = writer.WrittenSpan.ToArray();
        var reader = new JpegXlBitReader(data, 0, data.Length);
        if (error is not null)
        {
            var exception = Assert.Throws<InvalidImageContentException>(() => JpegXlPatchDictionary.Read(reader, width, height, extraChannelCount: 0, scope));
            Assert.Contains(error, exception.Message, StringComparison.Ordinal);
        }
        else
        {
            using var patches = JpegXlPatchDictionary.Read(reader, width, height, extraChannelCount: 0, scope);
            reader.EnsureNotOverrun();
        }
    }

    /// <summary>
    /// A palette of one color is a 1x1 meta-channel, whose shifts do not grow: each in-place squeeze keeps it and inserts an
    /// empty residual right after it, moving the channels that follow. The squeezes are read up to the limit of moved
    /// channels (2^22: 2895 squeezes) and rejected beyond it, before the samples are decoded.
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2895, false)]
    [InlineData(2896, true)]
    [InlineData(272 * 296, true)]
    public void RepeatedSqueezesOfAPaletteAreBounded(int squeezeCount, bool rejected)
    {
        // The palette moves the image channel; then the k-th squeeze moves the k + 1 channels after the palette: 2895
        // squeezes move 4,191,961 channels in all, 2896 move 4,194,857
        Assert.Equal(4_194_304, JpegXlModularImage.MaxChannelMoves);

        var squeezes = Enumerable.Repeat((Horizontal: true, InPlace: true, Begin: 0, Count: 1), squeezeCount).ToArray();
        var data = WriteModularTransforms(withPalette: true, squeezes);
        using var image = new JpegXlModularImage(8);
        image.AddChannel(1, 1, 0, 0);
        var reader = new JpegXlBitReader(data, 0, data.Length);
        if (rejected)
        {
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlModularDecoder.ReadTransforms(reader, image, TestContext.Current.CancellationToken));
            Assert.Contains("too many channels", exception.Message, StringComparison.Ordinal);
        }
        else
        {
            JpegXlModularDecoder.ReadTransforms(reader, image, TestContext.Current.CancellationToken);
            reader.EnsureNotOverrun();
            Assert.HasCount(squeezeCount + 2, image.Channels);
            Assert.Equal(squeezeCount + 1, image.MetaChannelCount);
        }
    }

    /// <summary>
    /// Squeezes that append their residuals move no channel: 1x1 channels, squeezed by blocks of 19 until their shifts reach
    /// 31 (30 horizontal squeezes, as a squeeze needs both shifts at most 30, then 31 vertical ones), have 62 times as many
    /// channels. 55 blocks (64,790 channels) are within the limit of 2^16 channels, 56 (65,968) are not.
    /// </summary>
    [Theory]
    [InlineData(55, false)]
    [InlineData(56, true)]
    public void SqueezesThatAddTooManyChannelsAreRejected(int blockCount, bool rejected)
    {
        const int BlockSize = 19;
        const int HorizontalSqueezes = 30;
        const int SqueezesPerBlock = HorizontalSqueezes + 31;
        var squeezes = new List<(bool Horizontal, bool InPlace, int Begin, int Count)>();
        for (var block = 0; block < blockCount; block++)
        {
            for (var i = 0; i < SqueezesPerBlock; i++)
            {
                squeezes.Add((i < HorizontalSqueezes, false, block * BlockSize, BlockSize));
            }
        }

        var data = WriteModularTransforms(withPalette: false, squeezes);
        using var image = new JpegXlModularImage(8);
        for (var i = 0; i < blockCount * BlockSize; i++)
        {
            image.AddChannel(1, 1, 0, 0);
        }

        var reader = new JpegXlBitReader(data, 0, data.Length);
        if (rejected)
        {
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlModularDecoder.ReadTransforms(reader, image, TestContext.Current.CancellationToken));
            Assert.Contains("too many channels", exception.Message, StringComparison.Ordinal);
        }
        else
        {
            JpegXlModularDecoder.ReadTransforms(reader, image, TestContext.Current.CancellationToken);
            reader.EnsureNotOverrun();
            Assert.HasCount(blockCount * BlockSize * (SqueezesPerBlock + 1), image.Channels);
        }
    }

    /// <summary>
    /// A squeeze keeps the negative shifts of a meta-channel, and undoing it keeps them too (libjxl 0.13 fixed the same
    /// disagreement between its two steps): three palettes of one color, a color transform of the three, then a squeeze of
    /// the first. Once the squeeze is undone, the color transform finds three channels of the same shifts.
    /// </summary>
    [Fact]
    public void UndoingASqueezeOfAPaletteKeepsItsShifts()
    {
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(UndoingASqueezeOfAPaletteKeepsItsShifts));
        using var writer = new LsbBitWriter(scope);
        writer.WriteU32(5, 0, 0, 1, 0, 2, 4, 18, 8);
        for (var begin = 0; begin < 3; begin++)
        {
            // A palette of one color of the channel of indexes, which follows the palettes already added
            writer.WriteBits(1, 2);
            writer.WriteU32((uint)begin, 0, 3, 8, 6, 72, 10, 1096, 13);
            writer.WriteU32(1, 1, 0, 3, 0, 4, 0, 1, 13);
            writer.WriteU32(1, 0, 8, 256, 10, 1280, 12, 5376, 16);
            writer.WriteU32(0, 0, 0, 1, 8, 257, 10, 1281, 16);
            writer.WriteBits(0, 4);
        }

        // A color transform of type 0 (no change) of the three palettes
        writer.WriteBits(0, 2);
        writer.WriteU32(0, 0, 3, 8, 6, 72, 10, 1096, 13);
        writer.WriteU32(0, 6, 0, 0, 2, 2, 4, 10, 6);

        // An in-place horizontal squeeze of the first palette
        writer.WriteBits(2, 2);
        writer.WriteU32(1, 0, 0, 1, 4, 9, 6, 41, 8);
        writer.WriteBool(true);
        writer.WriteBool(true);
        writer.WriteU32(0, 0, 3, 8, 6, 72, 10, 1096, 13);
        writer.WriteU32(1, 1, 0, 2, 0, 3, 0, 4, 4);
        writer.Finish();

        var data = writer.WrittenSpan.ToArray();
        using var image = new JpegXlModularImage(8);
        image.AddChannel(1, 1, 0, 0);
        var reader = new JpegXlBitReader(data, 0, data.Length);
        JpegXlModularDecoder.ReadTransforms(reader, image, TestContext.Current.CancellationToken);
        reader.EnsureNotOverrun();
        Assert.Equal(4, image.MetaChannelCount);

        var meter = new JpegXlWorkMeter(new WorkBudget(), freeUnits: 0);
        image.Transforms[4].Undo(image, meter, scope, TestContext.Current.CancellationToken);
        image.Transforms[3].Undo(image, meter, scope, TestContext.Current.CancellationToken);
        Assert.Equal(3, image.MetaChannelCount);
        Assert.All(image.Channels.Take(3), channel => channel.HorizontalShift == -1 && channel.VerticalShift == -1);
    }

    [Fact]
    public void ReadingModularTransformsChecksCancellation()
    {
        var squeezes = Enumerable.Repeat((Horizontal: true, InPlace: true, Begin: 0, Count: 1), 1000).ToArray();
        var data = WriteModularTransforms(withPalette: true, squeezes);
        using var image = new JpegXlModularImage(8);
        image.AddChannel(1, 1, 0, 0);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var reader = new JpegXlBitReader(data, 0, data.Length);
        Assert.Throws<OperationCanceledException>(() => JpegXlModularDecoder.ReadTransforms(reader, image, cancellation.Token));
        Assert.Single(image.Channels);
    }

    /// <summary>
    /// Writes the transforms of a Modular sub-bitstream: a palette of one color of the first channel, when asked, then
    /// squeeze transforms of at most 296 steps each.
    /// </summary>
    private static byte[] WriteModularTransforms(bool withPalette, IReadOnlyList<(bool Horizontal, bool InPlace, int Begin, int Count)> squeezes)
    {
        const int MaxStepsPerTransform = 296;
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(WriteModularTransforms));
        using var writer = new LsbBitWriter(scope);
        var squeezeTransformCount = (squeezes.Count + MaxStepsPerTransform - 1) / MaxStepsPerTransform;
        writer.WriteU32((uint)(squeezeTransformCount + (withPalette ? 1 : 0)), 0, 0, 1, 0, 2, 4, 18, 8);
        if (withPalette)
        {
            writer.WriteBits(1, 2);
            writer.WriteU32(0, 0, 3, 8, 6, 72, 10, 1096, 13);
            writer.WriteU32(1, 1, 0, 3, 0, 4, 0, 1, 13);
            writer.WriteU32(1, 0, 8, 256, 10, 1280, 12, 5376, 16);
            writer.WriteU32(0, 0, 0, 1, 8, 257, 10, 1281, 16);
            writer.WriteBits(0, 4);
        }

        for (var first = 0; first < squeezes.Count; first += MaxStepsPerTransform)
        {
            var stepCount = Math.Min(MaxStepsPerTransform, squeezes.Count - first);
            writer.WriteBits(2, 2);
            writer.WriteU32((uint)stepCount, 0, 0, 1, 4, 9, 6, 41, 8);
            for (var i = first; i < first + stepCount; i++)
            {
                var (horizontal, inPlace, begin, count) = squeezes[i];
                writer.WriteBool(horizontal);
                writer.WriteBool(inPlace);
                writer.WriteU32((uint)begin, 0, 3, 8, 6, 72, 10, 1096, 13);
                writer.WriteU32((uint)count, 1, 0, 2, 0, 3, 0, 4, 4);
            }
        }

        writer.Finish();
        return writer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// The sRGB transfer function of the XYB output computes its power with polynomials: on every other float of the curved
    /// segment up to 1, and on a stride of the floats above it, the power is within 3e-7 of the exact one (relative) and the
    /// encoded sample within 4e-7 of the exact encoding, a negative sample is the opposite of the encoding of its opposite,
    /// and the linear segment is exact.
    /// </summary>
    [Fact]
    public void SrgbTransferFunctionIsWithinItsBoundOfTheExactPower()
    {
        const double MaxRelativePowerError = 3e-7;
        const double MaxEncodingError = 4e-7;
        var first = BitConverter.SingleToInt32Bits(0.0031308f) + 1;
        var one = BitConverter.SingleToInt32Bits(1f);
        var last = BitConverter.SingleToInt32Bits(float.MaxValue);
        var worstPower = 0.0;
        var worstEncoding = 0.0;
        var samples = new float[4096];
        var expected = new double[samples.Length];
        var count = 0;
        for (var bits = first; bits <= last; bits += bits < one ? 2 : 4099)
        {
            var value = BitConverter.Int32BitsToSingle(bits);
            var power = Math.Pow(value, 1 / 2.4);
            worstPower = Math.Max(worstPower, Math.Abs((JpegXlColorTransform.PowerFiveTwelfths(value) / power) - 1));
            if (value <= 1)
            {
                samples[count] = (count & 1) == 0 ? value : -value;
                expected[count] = (1.055 * power) - 0.055;
                count++;
                if (count == samples.Length)
                {
                    worstEncoding = Math.Max(worstEncoding, Encode(samples, expected, count));
                    count = 0;
                }
            }
        }

        worstEncoding = Math.Max(worstEncoding, Encode(samples, expected, count));
        Assert.True(worstPower <= MaxRelativePowerError, $"The relative error of the power is {worstPower:E3}.");
        Assert.True(worstEncoding <= MaxEncodingError, $"The error of the encoding is {worstEncoding:E3}.");

        float[] linear = [0f, -0f, 1e-40f, 1e-6f, -0.001f, 0.0031308f, -0.0031308f];
        var encoded = linear.ToArray();
        JpegXlColorTransform.LinearToSrgb(encoded);
        Assert.Equal(Array.ConvertAll(linear, value => BitConverter.SingleToInt32Bits(MathF.CopySign(12.92f * MathF.Abs(value), value))), Array.ConvertAll(encoded, BitConverter.SingleToInt32Bits));

        float[] special = [float.PositiveInfinity, float.NegativeInfinity, float.NaN];
        JpegXlColorTransform.LinearToSrgb(special);
        Assert.Equal(float.PositiveInfinity, special[0]);
        Assert.Equal(float.NegativeInfinity, special[1]);
        Assert.True(float.IsNaN(special[2]));

        static double Encode(float[] samples, double[] expected, int count)
        {
            var encoded = samples.AsSpan(0, count).ToArray();
            JpegXlColorTransform.LinearToSrgb(encoded);
            var worst = 0.0;
            for (var i = 0; i < count; i++)
            {
                worst = Math.Max(worst, Math.Abs(Math.Abs(encoded[i]) - expected[i]));
                Assert.Equal(samples[i] < 0, float.IsNegative(encoded[i]));
            }

            return worst;
        }
    }

    /// <summary>
    /// The transfer functions other than sRGB give the same samples on every platform (the hashes are the same on macOS, Linux and
    /// Windows, with or without FMA), the encoded samples are within the rounding of the exact ones, whatever the length of the row.
    /// </summary>
    [Theory]
    [InlineData("bt709", "BF0D97EC2ACBE5E0")]
    [InlineData("pq", "A515A0402CDFCBEC")]
    [InlineData("hlg", "65139665F68FBD10")]
    [InlineData("gamma", "984475C1F41564FD")]
    [InlineData("system-gamma", "A3F719D3404E3173")]
    public void TransferFunctionsAreTheSameOnEveryPlatform(string name, string expectedHash)
    {
        var samples = new float[100_003];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = ((uint)i * 2654435761u * (1.5f / 4294967296f)) - 0.25f;
        }

        samples[0] = 0;
        samples[1] = 1;
        var encoded = samples.ToArray();
        Apply(encoded);
        for (var i = 0; i < samples.Length; i++)
        {
            var expected = Expected(samples[i]);
            Assert.True(Math.Abs(encoded[i] - expected) <= 1.2e-7 * Math.Max(Math.Abs(expected), 1e-6), $"{samples[i]:R}: {encoded[i]:R} instead of {expected:R}");
        }

        for (var length = 1; length < 10; length++)
        {
            var row = samples.AsSpan(0, length).ToArray();
            Apply(row);
            Assert.Equal(encoded.AsSpan(0, length).ToArray(), row);
        }

        byte[] bytes = [.. encoded.SelectMany(BitConverter.GetBytes)];
        Assert.Equal(expectedHash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..16]);

        void Apply(Span<float> row)
        {
            switch (name)
            {
                case "bt709":
                    JpegXlTransferFunctions.EncodeBt709(row);
                    break;
                case "pq":
                    JpegXlTransferFunctions.EncodePq(row, 0.1f);
                    break;
                case "hlg":
                    JpegXlTransferFunctions.EncodeHlg(row);
                    break;
                case "gamma":
                    JpegXlTransferFunctions.EncodeGamma(row, 1 / 2.2f);
                    break;
                default:
                    // The luminance is the first component, and the ratio is given by the last one
                    var ratios = new float[row.Length];
                    Array.Fill(ratios, 1f);
                    JpegXlTransferFunctions.ApplyHlgSystemGamma(row.ToArray(), new float[row.Length], ratios, [1f, 0f, 0f], 0.2f);
                    ratios.CopyTo(row);
                    break;
            }
        }

        double Expected(float value)
        {
            var magnitude = Math.Abs((double)value);
            var sign = value < 0 ? -1 : 1;
            switch (name)
            {
                case "bt709":
                    return sign * (magnitude < 0.018 ? 4.5 * magnitude : (1.099 * Math.Pow(magnitude, 0.45)) - 0.099);
                case "pq":
                    var power = Math.Pow(magnitude * 0.1f, 0.1593017578125);
                    return sign * Math.Pow((0.8359375 + (18.8515625 * power)) / (1 + (18.6875 * power)), 78.84375);
                case "hlg":
                    return sign * (magnitude <= 1.0 / 12 ? Math.Sqrt(3 * magnitude) : (0.17883277 * Math.Log((12 * magnitude) - 0.28466892)) + 0.55991073);
                case "gamma":
                    return value <= 1e-5f ? 0 : Math.Pow(value, 1 / 2.2f);
                default:
                    return Math.Pow(magnitude, 0.2f);
            }
        }
    }

    /// <summary>
    /// The groups of a frame are decoded by several workers when the configuration allows it (600x300 pixels: six groups,
    /// more than the 65,536 pixels that several workers need), and so are its LF groups (2,500 pixels: two of them), the rows
    /// converted from XYB and the ones that are written: the pixels are those of a single worker, for VarDCT frames of one
    /// pass and of several, with an alpha channel, and for Modular frames.
    /// </summary>
    [Theory]
    [InlineData(600, false, false)]
    [InlineData(600, true, false)]
    [InlineData(600, true, true)]
    [InlineData(2500, false, false)]
    [InlineData(2500, true, false)]
    [InlineData(2500, true, true)]
    public void FramesDecodedByWorkersHaveThePixelsOfOneWorker(int width, bool lossy, bool progressive)
    {
        var data = CreateNoisyFile(width, lossy, progressive);
        AssertFormat<Rgba32>();
        AssertFormat<Rgba64>();
        AssertFormat<RgbaFloat>();
        using var native = Image.Load(data);
        Assert.Equal(PixelFormat.Rgba32, native.PixelFormat);

        void AssertFormat<TPixel>()
            where TPixel : unmanaged
        {
            using var expected = Image.Load<TPixel>(data);
            foreach (var workers in (int[])[2, 4, 16])
            {
                using var decoded = Image.Load<TPixel>(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });
                Assert.Equal(GetFramePixels(expected.Frames[0]), GetFramePixels(decoded.Frames[0]));
            }
        }
    }

    /// <summary>A damaged file gives the same pixels or the same error whatever the number of workers, wherever the damage is: several LF groups and several groups may fail.</summary>
    [Fact]
    public void DamagedFramesFailWithTheSameErrorWhateverTheNumberOfWorkers()
    {
        var data = CreateNoisyFile(2500, lossy: true, progressive: false);
        var failures = 0;
        for (var i = 0; i < 60; i++)
        {
            // Half of the changes are in the first sections: the LF groups
            var damaged = data.ToArray();
            for (var change = 0; change < 3; change++)
            {
                var hash = (uint)((i * 3) + change + 1) * 2654435761u;
                var length = (i % 2 is 0 ? data.Length / 8 : data.Length) - 40;
                damaged[40 + (int)((hash >> 3) % (uint)length)] ^= (byte)(1 << (int)(hash & 7));
            }

            var expected = GetOutcome(damaged, workers: 1);
            failures += expected.Error is null ? 0 : 1;
            foreach (var workers in (int[])[2, 16])
            {
                var actual = GetOutcome(damaged, workers);
                Assert.Equal(expected.Error, actual.Error);
                Assert.Equal(expected.Pixels, actual.Pixels);
            }
        }

        Assert.NotEqual(0, failures);

        static (string? Error, Rgba32[]? Pixels) GetOutcome(byte[] data, int workers)
        {
            try
            {
                using var image = Image.Load<Rgba32>(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });
                return (null, GetFramePixels(image.Frames[0]));
            }
            catch (ImageException exception)
            {
                return ($"{exception.GetType()}: {exception.Message}", null);
            }
        }
    }

    /// <summary>
    /// The rows of a lossy frame that is only shown are stored as soon as they are decoded, except in the two last sizes, whose
    /// frames are too small or too narrow.
    /// The layers of the same file keep the samples of the whole frame: they are the same pixels, and the ones of a gray
    /// destination, of a deeper one and of a sequential reader are the same whatever the number of workers. The heights end
    /// next to a row of groups, where the last band is as small as the reach of the filters.
    /// </summary>
    [Theory]
    [InlineData(300, 1030, 90, false)]
    [InlineData(520, 769, 30, false)]
    [InlineData(520, 775, 95, true)]
    [InlineData(700, 1024, 20, false)]
    [InlineData(700, 1281, 60, true)]
    [InlineData(2100, 576, 75, false)]
    [InlineData(300, 520, 75, false)]
    [InlineData(256, 1100, 75, false)]
    public async Task RowsStoredWhileTheGroupsAreDecodedAreTheOnesOfTheWholeFrame(int width, int height, int quality, bool progressive)
    {
        var data = CreateOpaqueLossyFile(width, height, quality, progressive);
        using var layers = JpegXlLayeredImage.Load(data);
        using var layer = layers.Layers[0].Image.CloneAs<Rgb24>();
        await AssertPixels(GetFramePixels(layer.Frames[0]));
        await AssertPixels<Rgba32>(expected: null);
        await AssertPixels<Rgb48>(expected: null);
        await AssertPixels<RgbaFloat>(expected: null);
        await AssertPixels<Gray8>(expected: null);
        await AssertPixels<Gray16>(expected: null);

        async Task AssertPixels<TPixel>(TPixel[]? expected)
            where TPixel : unmanaged
        {
            foreach (var workers in (int[])[1, 2, 5, 16])
            {
                var options = new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } };
                using (var image = Image.Load<TPixel>(data, options))
                {
                    var actual = GetFramePixels(image.Frames[0]);
                    expected ??= actual;
                    Assert.Equal(expected, actual);
                }

                await using var reader = await Image.OpenReaderAsync<TPixel>(new MemoryStream(data), new ImageReaderOptions { Configuration = options.Configuration }, XunitCancellationToken);
                using var frame = await reader.ReadFrameAsync(XunitCancellationToken);
                Assert.NotNull(frame);
                Assert.Equal(expected, GetFramePixels(frame.Frames[0]));
            }
        }
    }

    /// <summary>A file that is cut or damaged gives the same error or the same pixels with every number of workers, in the rows that are stored while the groups are decoded.</summary>
    [Fact]
    public void DamagedRowsOfGroupsFailWithTheSameErrorWhateverTheNumberOfWorkers()
    {
        var data = CreateOpaqueLossyFile(600, 1000, quality: 75, progressive: false);
        var failures = 0;
        for (var i = 0; i < 60; i++)
        {
            var position = 100 + (int)((((uint)(i + 1) * 2654435761u) >> 3) % (uint)(data.Length - 100));
            var damaged = data.ToArray();
            if (i % 4 == 0)
            {
                damaged = damaged[..position];
            }
            else
            {
                // Two groups may fail
                damaged[position] ^= 0x55;
                damaged[Math.Min(data.Length - 1, position + 20_000)] ^= 0x55;
            }

            var expected = GetOutcome(damaged, workers: 1);
            failures += expected.Error is null ? 0 : 1;
            foreach (var workers in (int[])[2, 16])
            {
                var actual = GetOutcome(damaged, workers);
                Assert.Equal(expected.Error, actual.Error);
                Assert.Equal(expected.Pixels, actual.Pixels);
            }
        }

        Assert.NotEqual(0, failures);

        static (string? Error, Rgb24[]? Pixels) GetOutcome(byte[] data, int workers)
        {
            try
            {
                using var image = Image.Load<Rgb24>(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });
                return (null, GetFramePixels(image.Frames[0]));
            }
            catch (ImageException exception)
            {
                return ($"{exception.GetType()}: {exception.Message}", null);
            }
        }
    }

    /// <summary>
    /// The live-allocation limit reduces the number of rows of groups and of workers before it rejects the file, and the
    /// samples of the whole frame (12 bytes per pixel) are not needed.
    /// </summary>
    [Fact]
    public void RowsOfGroupsFitInALowLiveAllocationLimit()
    {
        const int Width = 1400;
        const int Height = 2100;
        var data = CreateOpaqueLossyFile(Width, Height, quality: 60, progressive: false);
        using var expected = Load(workers: 1, limit: 512);
        var expectedPixels = GetFramePixels(expected.Frames[0]);

        // The image takes 8.4 MiB, and the samples of the whole frame would take 33.6 MiB
        foreach (var limit in (int[])[24, 28, 36, 64])
        {
            foreach (var workers in (int[])[1, 4, 16])
            {
                using var image = Load(workers, limit);
                Assert.Equal(expectedPixels, GetFramePixels(image.Frames[0]));
            }
        }

        Assert.Throws<ImageResourceLimitException>(() => Load(workers: 4, limit: 10));

        // The limits that one worker needs do not reject the file with several
        for (var limit = 17; limit < 24; limit++)
        {
            Assert.Equal(IsDecoded(workers: 1, limit), IsDecoded(workers: 16, limit));
        }

        bool IsDecoded(int workers, int limit)
        {
            try
            {
                using var image = Load(workers, limit);
                return true;
            }
            catch (ImageResourceLimitException)
            {
                return false;
            }
        }

        Image<Rgb24> Load(int workers, int limit) => Image.Load<Rgb24>(data, new ImageDecodeOptions
        {
            Configuration = new ImageConfiguration
            {
                MaxDegreeOfParallelism = workers,
                Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit * 1024L * 1024 },
            },
        });
    }

    /// <summary>A cancellation requested while the groups are decoded stops every worker, and the next decoding is not affected.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public async Task CancellationStopsTheWorkersThatStoreTheRows(int workers)
    {
        var data = CreateOpaqueLossyFile(1400, 2100, quality: 90, progressive: false);
        var options = new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } };
        using var expected = Image.Load<Rgb24>(data, options);
        var expectedPixels = GetFramePixels(expected.Frames[0]);
        for (var delay = 0; delay < 40; delay += 2)
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.CancelAfter(delay);
            try
            {
                using var image = await Image.LoadAsync<Rgb24>(new MemoryStream(data), options, cancellation.Token);
                Assert.Equal(expectedPixels, GetFramePixels(image.Frames[0]));
            }
            catch (OperationCanceledException exception)
            {
                Assert.Equal(cancellation.Token, exception.CancellationToken);
            }
        }

        using var last = Image.Load<Rgb24>(data, options);
        Assert.Equal(expectedPixels, GetFramePixels(last.Frames[0]));
    }

    private static byte[] CreateOpaqueLossyFile(int width, int height, int quality, bool progressive)
    {
        var pixels = new Rgb24[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var noise = (byte)(((uint)((x * 73856093) ^ (y * 19349663)) * 2654435761u) >> 27);
                pixels[(y * width) + x] = new Rgb24((byte)((x / 3) + noise), (byte)((y / 5) + (x / 7)), (byte)(((x / 40) + (y / 24)) % 2 == 0 ? 220 : noise * 3));
            }
        }

        using var image = Image.ImportPixelData<Rgb24>(pixels, width, height);
        using var output = new MemoryStream();
        image.Save(output, new Formats.JpegXlEncoder { Compression = Formats.JpegXlCompression.Lossy, Quality = quality, Progressive = progressive });
        return output.ToArray();
    }

    private static TPixel[] GetFramePixels<TPixel>(ImageFrame<TPixel> frame)
        where TPixel : unmanaged
    {
        var pixels = new TPixel[frame.Width * frame.Height];
        frame.CopyPixelDataTo(pixels);
        return pixels;
    }

    private static byte[] CreateNoisyFile(int width, bool lossy, bool progressive)
    {
        var pixels = new Rgba32[width * 300];
        for (var y = 0; y < 300; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var noise = (byte)(((uint)((x * 73856093) ^ (y * 19349663)) * 2654435761u) >> 24);
                pixels[(y * width) + x] = new Rgba32((byte)(x + (noise >> 3)), (byte)((y * 2) + (x / 7)), noise, (byte)((x / 20) % 3 == 0 ? 255 : x + y));
            }
        }

        using var image = Image.ImportPixelData<Rgba32>(pixels, width, 300);
        using var output = new MemoryStream();
        image.Save(output, new Formats.JpegXlEncoder { Compression = lossy ? Formats.JpegXlCompression.Lossy : Formats.JpegXlCompression.Lossless, Progressive = progressive });
        return output.ToArray();
    }

    /// <summary>
    /// The samples of a channel become numbers where 1 is the largest integer: integers up to 31 bits are scaled by their
    /// depth, and floating-point samples of 16 to 32 bits are the numbers their bits encode, subnormal numbers included.
    /// </summary>
    [Theory]
    [InlineData(8, 0, 0, 0x0000_0000u)]
    [InlineData(8, 0, 255, 0x3F80_0000u)]
    [InlineData(31, 0, int.MaxValue, 0x3F80_0000u)]
    [InlineData(32, 8, 0x3E80_0000, 0x3E80_0000u)]
    [InlineData(16, 5, 0x3C00, 0x3F80_0000u)]
    [InlineData(16, 5, 0xC000, 0xC000_0000u)]
    [InlineData(16, 5, 0x8000, 0x8000_0000u)]
    [InlineData(16, 5, 0x7BFF, 0x477F_E000u)]
    [InlineData(16, 5, 0x0001, 0x3380_0000u)]
    [InlineData(16, 5, 0x0200, 0x3800_0000u)]
    [InlineData(16, 5, 0x7C00, 0x4780_0000u)]
    [InlineData(16, 8, 0x3E80, 0x3E80_0000u)]
    [InlineData(24, 7, 0x3D_0000, 0x3E80_0000u)]
    [InlineData(24, 8, 0x00_0001, 0x0000_0100u)]
    public void SamplesAreConvertedAccordingToTheirBitDepth(int bitsPerSample, int exponentBits, int sample, uint expectedBits)
    {
        var depth = new JpegXlBitDepth(bitsPerSample, exponentBits);
        var result = new float[1];
        depth.ToSingle([sample], result);
        Assert.Equal(expectedBits, BitConverter.SingleToUInt32Bits(result[0]));

        depth.ToSingle([depth.One], result);
        Assert.Equal(1f, result[0]);
    }

    [Theory]
    [InlineData(JpegXlExtraChannelInfo.TypeNonOptional, true)]
    [InlineData(7, false)]
    [InlineData(14, false)]
    [InlineData(17, false)]
    public void AnExtraChannelOfAnUnknownKindIsUnsupportedAndAReservedTypeIsInvalid(int type, bool isUnsupported)
    {
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(AnExtraChannelOfAnUnknownKindIsUnsupportedAndAReservedTypeIsInvalid));
        using var writer = new LsbBitWriter(scope);

        // An 8x8 image with one 8-bit extra channel of the type under test
        writer.WriteBits(0x0AFF, 16);
        writer.WriteBool(true);
        writer.WriteBits(0, 5);
        writer.WriteBits(0, 3);
        writer.WriteBits(0, 5);
        writer.WriteBool(false);
        writer.WriteBool(false);
        writer.WriteBool(false);
        writer.WriteU32(8, 8, 0, 10, 0, 12, 0, 1, 6);
        writer.WriteBool(false);
        writer.WriteU32(1, 0, 0, 1, 0, 2, 4, 1, 12);
        writer.WriteBool(false);
        writer.WriteEnum(type);
        writer.WriteBool(false);
        writer.WriteU32(8, 8, 0, 10, 0, 12, 0, 1, 6);
        writer.WriteU32(0, 0, 0, 3, 0, 4, 0, 1, 3);
        writer.WriteU32(0, 0, 0, 0, 4, 16, 5, 48, 10);
        writer.WriteBool(false);
        writer.WriteBool(false);
        writer.WriteBool(true);
        writer.WriteU64(0);
        writer.WriteBool(true);
        writer.ZeroPadToByte();
        writer.Finish();
        var data = writer.WrittenSpan.ToArray();

        if (isUnsupported)
        {
            Assert.Equal("JPEG XL non-optional extra channel", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(data)).Feature);
        }
        else
        {
            Assert.Contains("does not define", Assert.Throws<InvalidImageContentException>(() => Image.Identify(data)).Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A frame is blended over the one below with the second alpha channel of the image, which the feature policy ignores:
    /// that channel can be stored as floating-point numbers or as 31-bit integers, and it weights the colors by 0.25.
    /// </summary>
    [Theory]
    [InlineData(32, 8, 0x3F80_0000, 0x3E80_0000)]
    [InlineData(16, 5, 0x3C00, 0x3400)]
    [InlineData(16, 8, 0x3F80, 0x3E80)]
    [InlineData(24, 7, 0x3F_0000, 0x3D_0000)]
    [InlineData(31, 0, int.MaxValue, 536_870_912)]
    [InlineData(16, 0, 65_535, 16_384)]
    public void FramesAreBlendedWithAnExtraChannelOfAnyDepth(int bitsPerSample, int exponentBits, int one, int quarter)
    {
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(FramesAreBlendedWithAnExtraChannelOfAnyDepth));
        using var writer = new LsbBitWriter(scope);

        // An 8x8 sRGB image with two extra channels: the 8-bit alpha channel of the image, then an alpha channel of the depth under test
        writer.WriteBits(0x0AFF, 16);
        writer.WriteBool(true);
        writer.WriteBits(0, 5);
        writer.WriteBits(0, 3);
        writer.WriteBits(0, 5);
        writer.WriteBool(false);
        writer.WriteBool(false);
        writer.WriteBool(false);
        writer.WriteU32(8, 8, 0, 10, 0, 12, 0, 1, 6);
        writer.WriteBool(false);
        writer.WriteU32(2, 0, 0, 1, 0, 2, 4, 1, 12);
        writer.WriteBool(true);
        writer.WriteBool(false);
        writer.WriteEnum(JpegXlExtraChannelInfo.TypeAlpha);
        writer.WriteBool(exponentBits != 0);
        if (exponentBits != 0)
        {
            writer.WriteU32((uint)bitsPerSample, 32, 0, 16, 0, 24, 0, 1, 6);
            writer.WriteBits((uint)exponentBits - 1, 4);
        }
        else
        {
            writer.WriteU32((uint)bitsPerSample, 8, 0, 10, 0, 12, 0, 1, 6);
        }

        writer.WriteU32(0, 0, 0, 3, 0, 4, 0, 1, 3);
        writer.WriteU32(0, 0, 0, 0, 4, 16, 5, 48, 10);
        writer.WriteBool(false);
        writer.WriteBool(false);
        writer.WriteBool(true);
        writer.WriteU64(0);
        writer.WriteBool(true);
        writer.ZeroPadToByte();

        // A red frame kept as reference 0, then a blue frame blended over it with the second alpha channel
        WriteFrame(isLast: false, red: 200, blue: 0, secondAlpha: one);
        WriteFrame(isLast: true, red: 0, blue: 200, secondAlpha: quarter);
        writer.Finish();

        using var image = Image.Load<Rgba32>(writer.WrittenSpan.ToArray());
        var pixels = new Rgba32[64];
        image.Frames[0].CopyPixelDataTo(pixels);
        Assert.All(pixels, pixel => Assert.Equal(new Rgba32(150, 0, 50, 255), pixel));

        void WriteFrame(bool isLast, int red, int blue, int secondAlpha)
        {
            // A Modular frame of one group, without restoration filters
            writer.WriteBool(false);
            writer.WriteBits(JpegXlFrameHeader.TypeRegular, 2);
            writer.WriteBool(true);
            writer.WriteU64(0);
            writer.WriteBool(false);
            writer.WriteBits(0, 2);
            writer.WriteBits(0, 2);
            writer.WriteBits(0, 2);
            writer.WriteBits(1, 2);
            writer.WriteU32(1, 1, 0, 2, 0, 3, 0, 4, 3);
            writer.WriteBool(false);
            if (isLast)
            {
                // The colors are blended with the extra channel 1 over the reference 0
                writer.WriteU32(JpegXlBlendingInfo.ModeBlend, 0, 0, 1, 0, 2, 0, 3, 2);
                writer.WriteU32(1, 0, 0, 1, 0, 2, 0, 3, 3);
                writer.WriteBool(false);
                writer.WriteBits(0, 2);
            }
            else
            {
                writer.WriteU32(JpegXlBlendingInfo.ModeReplace, 0, 0, 1, 0, 2, 0, 3, 2);
            }

            writer.WriteU32(JpegXlBlendingInfo.ModeReplace, 0, 0, 1, 0, 2, 0, 3, 2);
            writer.WriteU32(JpegXlBlendingInfo.ModeReplace, 0, 0, 1, 0, 2, 0, 3, 2);
            writer.WriteBool(isLast);
            if (!isLast)
            {
                // Saved as reference 0, after its color transform
                writer.WriteBits(0, 2);
                writer.WriteBool(false);
            }

            writer.WriteU32(0, 0, 0, 0, 4, 16, 5, 48, 10);
            writer.WriteBool(false);
            writer.WriteBool(false);
            writer.WriteBits(0, 2);
            writer.WriteU64(0);
            writer.WriteU64(0);

            // The only section: LfGlobal with the default LF dequantization, no global tree, and the whole image
            using var section = new LsbBitWriter(scope);
            section.WriteBool(true);
            section.WriteBool(false);
            using (var modular = new JpegXlModularImage(8))
            {
                int[] samples = [red, 0, blue, 255, secondAlpha];
                foreach (var sample in samples)
                {
                    modular.AddChannel(8, 8, 0, 0);
                    var channel = modular.Channels[^1];
                    channel.Allocate(scope);
                    channel.Samples.Fill(sample);
                }

                JpegXlModularEncoder.Encode(section, modular, colorChannelCount: 3, effort: 1, scope, TestContext.Current.CancellationToken);
            }

            section.Finish();
            JpegXlHeaderWriter.WriteToc(writer, [section.WrittenSpan.Length]);
            writer.WriteAlignedBytes(section.WrittenSpan);
        }
    }

    /// <summary>
    /// The colors of an image whose alpha is premultiplied are divided by it; a color above its alpha is clamped, and a
    /// transparent pixel of integer samples has no color.
    /// </summary>
    [Fact]
    public void PremultipliedColorsAreDividedByTheirAlpha()
    {
        // Each row is a pixel: red, green, blue, alpha, then the colors expected
        (int Red, int Green, int Blue, int Alpha, int ExpectedRed, int ExpectedGreen, int ExpectedBlue)[] pixels =
        [
            (10, 20, 255, 255, 10, 20, 255),
            (64, 0, 128, 128, 128, 0, 255),
            (1, 2, 3, 4, 64, 128, 191),
            (200, 128, 1, 128, 255, 255, 2),
            (0, 1, 1, 1, 0, 255, 255),
            (9, 0, 1, 0, 0, 0, 0),
            (0, 0, 0, 0, 0, 0, 0),
            (50, 100, 150, 200, 64, 128, 191),
        ];

        var data = CreatePremultipliedImage(hasBlackChannel: false, pixels);
        using (var image = Image.Load<Rgba32>(data))
        {
            Assert.Equal(PixelFormat.Rgba32, Image.Identify(data).PixelFormat);
            for (var x = 0; x < 8; x++)
            {
                var pixel = pixels[x];
                Assert.Equal(new Rgba32((byte)pixel.ExpectedRed, (byte)pixel.ExpectedGreen, (byte)pixel.ExpectedBlue, (byte)pixel.Alpha), image.Frames[0][x, 3]);
            }
        }

        // The layers are images of straight alpha, and the black channel of a CMYK image is not multiplied
        Assert.Equal("layers with premultiplied alpha", Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlLayeredImage.Load(data)).Feature);
        Assert.Equal("CMYK with premultiplied alpha", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(CreatePremultipliedImage(hasBlackChannel: true, pixels))).Feature);

        static byte[] CreatePremultipliedImage(bool hasBlackChannel, (int Red, int Green, int Blue, int Alpha, int ExpectedRed, int ExpectedGreen, int ExpectedBlue)[] pixels)
        {
            var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(PremultipliedColorsAreDividedByTheirAlpha));
            using var writer = new LsbBitWriter(scope);

            // An 8x8 sRGB image of 8 bits, its alpha channel and, when there is one, its black channel
            writer.WriteBits(0x0AFF, 16);
            writer.WriteBool(true);
            writer.WriteBits(0, 5);
            writer.WriteBits(0, 3);
            writer.WriteBits(0, 5);
            writer.WriteBool(false);
            writer.WriteBool(false);
            WriteBitDepth();
            writer.WriteBool(false);
            writer.WriteU32(hasBlackChannel ? 2u : 1u, 0, 0, 1, 0, 2, 4, 1, 12);
            WriteExtraChannel(JpegXlExtraChannelInfo.TypeAlpha);
            writer.WriteBool(true);
            if (hasBlackChannel)
            {
                WriteExtraChannel(JpegXlExtraChannelInfo.TypeBlack);
            }

            writer.WriteBool(false);
            writer.WriteBool(true);
            writer.WriteU64(0);
            writer.WriteBool(true);
            writer.ZeroPadToByte();
            JpegXlHeaderWriter.WriteFrameHeader(writer, JpegXlFrameSettings.Lossless, isXybEncoded: false, hasAlpha: true, duration: null, isLast: true);

            using var section = new LsbBitWriter(scope);
            section.WriteBool(true);
            section.WriteBool(false);
            using (var modular = new JpegXlModularImage(8))
            {
                for (var c = 0; c < 4; c++)
                {
                    modular.AddChannel(8, 8, 0, 0);
                    modular.Channels[c].Allocate(scope);
                    for (var i = 0; i < 64; i++)
                    {
                        var pixel = pixels[i % 8];
                        modular.Channels[c].Samples[i] = c switch { 0 => pixel.Red, 1 => pixel.Green, 2 => pixel.Blue, _ => pixel.Alpha };
                    }
                }

                JpegXlModularEncoder.Encode(section, modular, colorChannelCount: 3, effort: 1, scope, TestContext.Current.CancellationToken);
            }

            section.Finish();
            JpegXlHeaderWriter.WriteToc(writer, [section.WrittenSpan.Length]);
            writer.WriteAlignedBytes(section.WrittenSpan);
            writer.Finish();
            return writer.WrittenSpan.ToArray();

            void WriteBitDepth()
            {
                writer.WriteBool(false);
                writer.WriteU32(8, 8, 0, 10, 0, 12, 0, 1, 6);
            }

            void WriteExtraChannel(int type)
            {
                writer.WriteBool(false);
                writer.WriteEnum(type);
                WriteBitDepth();
                writer.WriteU32(0, 0, 0, 3, 0, 4, 0, 1, 3);
                writer.WriteU32(0, 0, 0, 0, 4, 16, 5, 48, 10);
            }
        }
    }

    /// <summary>
    /// A codestream may declare more extra channels than the 256 of level 10, as libjxl decodes: a frame is blended over the
    /// one below with the second alpha channel, whatever the number of the other channels.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(JpegXlFormat.MaxStackChannels + 1)]
    [InlineData(300)]
    public void FramesAreBlendedWithManyExtraChannels(int extraChannelCount)
    {
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(FramesAreBlendedWithManyExtraChannels));
        using var writer = new LsbBitWriter(scope);

        // An 8x8 sRGB image whose extra channels are all 8-bit alpha channels
        writer.WriteBits(0x0AFF, 16);
        writer.WriteBool(true);
        writer.WriteBits(0, 5);
        writer.WriteBits(0, 3);
        writer.WriteBits(0, 5);
        writer.WriteBool(false);
        writer.WriteBool(false);
        writer.WriteBool(false);
        writer.WriteU32(8, 8, 0, 10, 0, 12, 0, 1, 6);
        writer.WriteBool(false);
        writer.WriteU32((uint)extraChannelCount, 0, 0, 1, 0, 2, 4, 1, 12);
        for (var i = 0; i < extraChannelCount; i++)
        {
            writer.WriteBool(true);
        }

        writer.WriteBool(false);
        writer.WriteBool(true);
        writer.WriteU64(0);
        writer.WriteBool(true);
        writer.ZeroPadToByte();

        // A red frame kept as reference 0, then a blue frame blended over it with the second alpha channel
        WriteFrame(isLast: false, red: 200, blue: 0, secondAlpha: 255);
        WriteFrame(isLast: true, red: 0, blue: 200, secondAlpha: 64);
        writer.Finish();

        using var image = Image.Load<Rgba32>(writer.WrittenSpan.ToArray());
        var pixels = new Rgba32[64];
        image.Frames[0].CopyPixelDataTo(pixels);
        Assert.All(pixels, pixel => Assert.Equal(new Rgba32(150, 0, 50, 255), pixel));

        void WriteFrame(bool isLast, int red, int blue, int secondAlpha)
        {
            // A Modular frame of one group, without restoration filters
            writer.WriteBool(false);
            writer.WriteBits(JpegXlFrameHeader.TypeRegular, 2);
            writer.WriteBool(true);
            writer.WriteU64(0);
            writer.WriteBool(false);
            writer.WriteBits(0, 2);
            for (var i = 0; i < extraChannelCount; i++)
            {
                writer.WriteBits(0, 2);
            }

            writer.WriteBits(1, 2);
            writer.WriteU32(1, 1, 0, 2, 0, 3, 0, 4, 3);
            writer.WriteBool(false);
            if (isLast)
            {
                // The colors are blended with the extra channel 1 over the reference 0
                writer.WriteU32(JpegXlBlendingInfo.ModeBlend, 0, 0, 1, 0, 2, 0, 3, 2);
                writer.WriteU32(1, 0, 0, 1, 0, 2, 0, 3, 3);
                writer.WriteBool(false);
                writer.WriteBits(0, 2);
            }
            else
            {
                writer.WriteU32(JpegXlBlendingInfo.ModeReplace, 0, 0, 1, 0, 2, 0, 3, 2);
            }

            for (var i = 0; i < extraChannelCount; i++)
            {
                writer.WriteU32(JpegXlBlendingInfo.ModeReplace, 0, 0, 1, 0, 2, 0, 3, 2);
            }

            writer.WriteBool(isLast);
            if (!isLast)
            {
                // Saved as reference 0, after its color transform
                writer.WriteBits(0, 2);
                writer.WriteBool(false);
            }

            writer.WriteU32(0, 0, 0, 0, 4, 16, 5, 48, 10);
            writer.WriteBool(false);
            writer.WriteBool(false);
            writer.WriteBits(0, 2);
            writer.WriteU64(0);
            writer.WriteU64(0);

            // The only section: LfGlobal with the default LF dequantization, no global tree, and the whole image
            using var section = new LsbBitWriter(scope);
            section.WriteBool(true);
            section.WriteBool(false);
            using (var modular = new JpegXlModularImage(8))
            {
                for (var c = 0; c < 3 + extraChannelCount; c++)
                {
                    var sample = c switch
                    {
                        0 => red,
                        2 => blue,
                        3 => 255,
                        4 => secondAlpha,
                        _ => 0,
                    };
                    modular.AddChannel(8, 8, 0, 0);
                    var channel = modular.Channels[^1];
                    channel.Allocate(scope);
                    channel.Samples.Fill(sample);
                }

                JpegXlModularEncoder.Encode(section, modular, colorChannelCount: 3, effort: 1, scope, TestContext.Current.CancellationToken);
            }

            section.Finish();
            JpegXlHeaderWriter.WriteToc(writer, [section.WrittenSpan.Length]);
            writer.WriteAlignedBytes(section.WrittenSpan);
        }
    }

    [Fact]
    public void ManyExtraChannelsAreDecodedAsLibjxlDoes()
    {
        using var image = Image.Load<Rgba32>(JpegXlTestFiles.ManyExtraChannels);
        var pixels = new Rgba32[64];
        image.Frames[0].CopyPixelDataTo(pixels);
        Assert.All(pixels, pixel => Assert.Equal(new Rgba32(150, 0, 50, 255), pixel));
    }

    private static Rgba64[] GetPixels(ImageFrame<Rgba64> frame)
    {
        var pixels = new Rgba64[frame.Width * frame.Height];
        frame.CopyPixelDataTo(pixels);
        return pixels;
    }

    private static float[] GetFloatSamples(Image image)
    {
        var bytes = new byte[image.Width * image.Height * 16];
        image.Frames[0].CopyPixelBytesTo(bytes);
        return [.. Enumerable.Range(0, bytes.Length / 4).Select(i => BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 4)))];
    }

    private static Half[] GetHalfSamples(Image image)
    {
        var bytes = new byte[image.Width * image.Height * 8];
        image.Frames[0].CopyPixelBytesTo(bytes);
        return [.. Enumerable.Range(0, bytes.Length / 2).Select(i => BinaryPrimitives.ReadHalfLittleEndian(bytes.AsSpan(i * 2)))];
    }

    private static byte[] GetFile(string name) => name switch
    {
        nameof(JpegXlTestFiles.Rgb) => JpegXlTestFiles.Rgb,
        nameof(JpegXlTestFiles.RgbaContainer) => JpegXlTestFiles.RgbaContainer,
        nameof(JpegXlTestFiles.Gray16Container) => JpegXlTestFiles.Gray16Container,
        nameof(JpegXlTestFiles.LayeredAnimation) => JpegXlTestFiles.LayeredAnimation,
        nameof(JpegXlTestFiles.SplitCodestreamWithXmp) => JpegXlTestFiles.SplitCodestreamWithXmp,
        nameof(JpegXlTestFiles.SplitCodestreamWithCompressedXmp) => JpegXlTestFiles.SplitCodestreamWithCompressedXmp,
        nameof(JpegXlTestFiles.Oriented12Bit) => JpegXlTestFiles.Oriented12Bit,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown file."),
    };

    private static ImageIdentifyOptions Limits(ImageResourceLimits limits, ImageIdentifyMode mode = ImageIdentifyMode.Header)
        => new() { Mode = mode, Configuration = new ImageConfiguration { Limits = limits } };

    private static string Describe(ImageInfo info)
        => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{info.Format} {info.Width}x{info.Height} {info.PixelFormat} {info.ColorModel} {info.BitsPerComponent} frames={info.FrameCount} animated={info.IsAnimated} alpha={info.MayHaveTransparency} plays={info.Animation?.TotalPlays} orientation={info.Metadata.Orientation} xmp={info.Metadata.XmpProfile?.Data.Length} exif={info.Metadata.ExifProfile?.Data.Length} icc={info.Metadata.IccProfile?.Data.Length} cicp={info.Metadata.Cicp} transfer={info.Metadata.TransferFunction} mode={info.IdentifyMode}");
    /// <summary>The section H.5.2 of the standard as it is written: the reference of <see cref="JpegXlWeightedPredictor"/>.</summary>
    private sealed class WeightedPredictorTranscription(JpegXlWeightedPredictorHeader header, int width)
    {
        private readonly int _rowLength = width + 2;
        private readonly int[] _errors = new int[(width + 2) * 2];
        private readonly uint[][] _subErrors = [new uint[(width + 2) * 2], new uint[(width + 2) * 2], new uint[(width + 2) * 2], new uint[(width + 2) * 2]];
        private readonly long[] _subPredictions = new long[4];
        private long _prediction;

        public long Predict(int x, int y, long north, long west, long northEast, long northWest, long northNorth, out int maxError)
        {
            var previousRow = (y & 1) != 0 ? _rowLength : 0;
            var currentRow = _rowLength - previousRow;
            var positionN = previousRow + x;
            var positionNE = x < width - 1 ? positionN + 1 : positionN;
            var positionNW = x > 0 ? positionN - 1 : positionN;
            var weights = new uint[4];
            for (var i = 0; i < 4; i++)
            {
                var error = _subErrors[i][positionN] + _subErrors[i][positionNE] + _subErrors[i][positionNW];
                var shift = Math.Max(0, System.Numerics.BitOperations.Log2((ulong)error + 1) - 5);
                weights[i] = 4 + ((header.Weights[i] * (uint)((1 << 24) / ((error >> shift) + 1))) >> shift);
            }

            north <<= 3;
            west <<= 3;
            northEast <<= 3;
            northWest <<= 3;
            northNorth <<= 3;
            long errorW = x == 0 ? 0 : _errors[currentRow + x - 1];
            long errorN = _errors[positionN];
            long errorNW = _errors[positionNW];
            long errorNE = _errors[positionNE];
            long largest = errorW;
            foreach (var error in new[] { errorN, errorNW, errorNE })
            {
                if (Math.Abs(error) > Math.Abs(largest))
                {
                    largest = error;
                }
            }

            maxError = (int)largest;
            _subPredictions[0] = west + northEast - north;
            _subPredictions[1] = north - (((errorW + errorN + errorNE) * header.P1) >> 5);
            _subPredictions[2] = west - (((errorW + errorN + errorNW) * header.P2) >> 5);
            _subPredictions[3] = north - (((errorNW * header.P3A) + (errorN * header.P3B) + (errorNE * header.P3C) + ((northNorth - north) * header.P3D) + ((northWest - west) * header.P3E)) >> 5);
            var logWeight = System.Numerics.BitOperations.Log2(weights[0] + weights[1] + weights[2] + weights[3]) - 4;
            uint weightSum = 0;
            for (var i = 0; i < 4; i++)
            {
                weights[i] >>= logWeight;
                weightSum += weights[i];
            }

            var total = (long)(weightSum >> 1) - 1;
            for (var i = 0; i < 4; i++)
            {
                total += _subPredictions[i] * weights[i];
            }

            var prediction = (total * ((1 << 24) / weightSum)) >> 24;
            if (((errorN ^ errorW) | (errorN ^ errorNW)) <= 0)
            {
                prediction = Math.Clamp(prediction, Math.Min(west, Math.Min(northEast, north)), Math.Max(west, Math.Max(northEast, north)));
            }

            _prediction = prediction;
            return (prediction + 3) >> 3;
        }

        public void Update(int value, int x, int y)
        {
            var previousRow = (y & 1) != 0 ? _rowLength : 0;
            var currentRow = _rowLength - previousRow;
            var scaled = (long)value << 3;
            _errors[currentRow + x] = (int)(_prediction - scaled);
            for (var i = 0; i < 4; i++)
            {
                var error = (uint)((Math.Abs(_subPredictions[i] - scaled) + 3) >> 3);
                _subErrors[i][currentRow + x] = error;
                _subErrors[i][previousRow + x + 1] += error;
            }
        }
    }
}
