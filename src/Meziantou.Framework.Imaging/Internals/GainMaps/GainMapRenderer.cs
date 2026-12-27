using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Applies a gain map to a base image (ISO 21496-1, section 5, and the Adobe "Gain map" specification, which Ultra HDR
/// follows): <c>alternate = (base + baseOffset) * exp2(lerp(min, max, pow(g, 1 / gamma)) * weight) - alternateOffset</c>
/// per channel, in linear light. The gain is the one of the rendition of the larger headroom: the weight is negative when
/// the base image has it.
/// </summary>
internal static class GainMapRenderer
{
    // The CICP primaries that an ICC profile of a base image is compared with: sRGB (BT.709), Display P3, DCI-P3, BT.2020
    private static ReadOnlySpan<byte> RecognizedPrimaries => [1, 12, 11, 9];

    private const byte LinearTransfer = 8;
    private const double Ln2 = 0.693147180559945309;

    /// <summary>Applies a gain map to a base image.</summary>
    /// <param name="baseImage">The base image: its first frame is used.</param>
    /// <param name="gainMap">The gain map image: its first frame is used.</param>
    /// <param name="metadata">The parameters of the gain map.</param>
    /// <param name="weight">How much of the gain applies, from 0 to 1 (<see cref="GainMapMetadata.GetWeight(double)"/>).</param>
    /// <param name="alternatePrimaries">The CICP primaries of the alternate rendition, or <see langword="null"/> when they are not known.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    public static Image<RgbaFloat> Render(Image baseImage, Image gainMap, GainMapMetadata metadata, double weight, byte? alternatePrimaries, CancellationToken cancellationToken)
    {
        // The gains are those of the rendition of the larger headroom over the other one: they are taken off a base image
        // that is the former
        if (metadata.AlternateHdrHeadroom < metadata.BaseHdrHeadroom)
            weight = -weight;

        var width = baseImage.Width;
        var height = baseImage.Height;
        using var linearizer = BaseLinearizer.Create(baseImage);
        linearizer.EnsureWithinBudget((long)width * height);

        // The gain applies in the color space of the base image, or in the one of the alternate rendition
        var primaries = linearizer.Primaries;
        double[]? toAlternate = null;
        if (!metadata.UseBaseColorSpace)
        {
            if (alternatePrimaries is not { } alternate)
                throw new UnsupportedImageFeatureException("The gain map applies in the color space of the alternate rendition, which is not known.", ImageFormat.Unknown, "Gain map in the color space of the alternate rendition");

            if (alternate != primaries)
            {
                toAlternate = GetConversionMatrix(primaries, alternate);
                primaries = alternate;
            }
        }

#pragma warning disable CA2000 // The caller disposes the result, which is disposed here when an exception is thrown
        var result = new Image<RgbaFloat>(width, height, default, baseImage.Configuration);
#pragma warning restore CA2000
        try
        {
            RenderRows(baseImage, gainMap, result, metadata, weight, linearizer, toAlternate, cancellationToken);
            var resultMetadata = result.Metadata;
            var source = baseImage.Metadata;
            resultMetadata.SourceFormat = source.SourceFormat;
            resultMetadata.Orientation = source.Orientation;
            resultMetadata.ExifProfile = source.ExifProfile;
            resultMetadata.XmpProfile = source.XmpProfile;
            resultMetadata.SetResolution(source.Resolution, source.IsResolutionFromExif);
            resultMetadata.PixelAspectRatio = source.PixelAspectRatio;
            if (primaries is 1)
            {
                resultMetadata.TransferFunction = ColorTransferFunction.Linear;
            }
            else
            {
                resultMetadata.Cicp = new CicpColorDescription(primaries, LinearTransfer, matrixCoefficients: 0, fullRange: true);
            }

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>Gets the CICP primaries of an ICC profile: those of its <c>cicp</c> tag for a high dynamic range profile, or the ones its colorants match among sRGB, Display P3, DCI-P3 and BT.2020.</summary>
    /// <param name="profile">The profile.</param>
    /// <returns>The primaries, or <see langword="null"/> when they are not one of those above or when the profile cannot be used.</returns>
    public static byte? TryGetPrimaries(IccProfile profile)
    {
        // The curves of a high dynamic range profile approximate the functions that its tag names
        if (profile.Cicp is { } cicp && CicpTransfer.IsHdr(cicp.TransferCharacteristics) && CicpPrimaries.IsSupported(cicp.ColorPrimaries))
            return cicp.ColorPrimaries;

        if (profile.ColorSpace != IccProfileColorSpace.Rgb)
            return null;

        try
        {
            return TryMatchPrimaries(profile, out var primaries, out _) ? primaries : null;
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException)
        {
            return null;
        }
    }

    // The rows are independent: each worker renders a band of them, with buffers of its own
    private static void RenderRows(Image baseImage, Image gainMap, Image<RgbaFloat> result, GainMapMetadata metadata, double weight, BaseLinearizer linearizer, double[]? toAlternate, CancellationToken cancellationToken)
    {
        var baseFrame = baseImage.Frames[0];
        var gainFrame = gainMap.Frames[0];
        var width = baseImage.Width;
        var height = baseImage.Height;
        var gainWidth = gainMap.Width;
        var gainHeight = gainMap.Height;

        // A grayscale gain map with one set of parameters gives the three channels the same gain
        var gainChannels = metadata.Channels.Count is not 3 && PixelFormats.IsGrayscale(gainMap.PixelFormat) ? 1 : 3;
        var baseStorage = baseFrame.GetStorage();
        var gainStorage = gainFrame.GetStorage();
        var resultStorage = result.Frames[0].GetStorage();
        using var baseLease = baseStorage.AcquireLease();
        using var gainLease = gainStorage.AcquireLease();
        using var resultLease = resultStorage.AcquireLease();

        // The samples of the gain map cover the base image: their centers are aligned, and a sample is interpolated
        // bilinearly between the four nearest ones (clamped to the edges)
        var columnScale = (double)gainWidth / width;
        var rowScale = (double)gainHeight / height;
        var left = new int[width];
        var right = new int[width];
        var columnWeights = new double[width];
        for (var x = 0; x < width; x++)
        {
            GetNeighbors((x + 0.5) * columnScale - 0.5, gainWidth, out left[x], out right[x], out columnWeights[x]);
        }

        var workers = RowBands.GetWorkerCount(baseImage.Size, baseImage.Configuration.EffectiveMaxDegreeOfParallelism);
        var scope = result.Owner.Scope;
        var buffers = new Av1PooledArray<double>?[workers];
        try
        {
            for (var worker = 0; worker < workers; worker++)
            {
                buffers[worker] = Av1PooledArray<double>.Rent(scope, RowBuffers.GetLength(width, gainWidth, gainChannels), clear: false, AllocationKind.Temporary);
            }

            if (workers is 1)
            {
                RenderBand(0);
            }
            else
            {
                RowBands.RunParallel(workers, RenderBand);
            }
        }
        finally
        {
            foreach (var buffer in buffers)
            {
                buffer?.Dispose();
            }
        }

        void RenderBand(int band)
        {
            var row = new RowBuffers(buffers[band]!.Span, width, gainWidth, gainChannels);
            var topIndex = -1;
            var bottomIndex = -1;
            var end = RowBands.GetBandStart(height, band + 1, workers);
            for (var y = RowBands.GetBandStart(height, band, workers); y < end; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                GetNeighbors((y + 0.5) * rowScale - 0.5, gainHeight, out var top, out var bottom, out var rowWeight);

                // The rows are read from top to bottom: the bottom row of a pair is often the top one of the next pair
                if (top != topIndex && top == bottomIndex)
                {
                    row.SwapGainRows();
                    (topIndex, bottomIndex) = (bottomIndex, topIndex);
                }

                if (top != topIndex)
                {
                    LoadGainRow(row, row.TopGains, top);
                    topIndex = top;
                }

                if (bottom != top && bottom != bottomIndex)
                {
                    LoadGainRow(row, row.BottomGains, bottom);
                    bottomIndex = bottom;
                }

                baseFrame.ReadConvertedRgba64(baseStorage, y, 0, row.BasePixels);
                linearizer.Linearize(row.BasePixels, row.GetColors(0), row.GetColors(1), row.GetColors(2));
                if (toAlternate is not null)
                    Multiply(toAlternate, row.GetColors(0), row.GetColors(1), row.GetColors(2));

                for (var c = 0; c < 3; c++)
                {
                    var channel = metadata.Channels[metadata.Channels.Count is 3 ? c : 0];
                    if (c < gainChannels)
                        ComputeFactors(row.GetTopGains(c), bottom == top ? row.GetTopGains(c) : row.GetBottomGains(c), rowWeight, channel, weight, row.Factors);

                    ApplyFactors(row.GetColors(c), row.Factors, channel.BaseOffset, channel.AlternateOffset);
                }

                Store(row, unsafe(MemoryMarshal.Cast<byte, RgbaFloat>(resultStorage.GetRowSpanCore(y)))[..width]);
            }
        }

        // The samples of a row of the gain map at each column of the base image. The samples are the coded values in [0, 1]:
        // a grayscale gain map has the same value for the three channels
        void LoadGainRow(RowBuffers row, Span<double> gains, int y)
        {
            var pixels = row.GainPixels;
            var samples = row.GainSamples;
            gainFrame.ReadConvertedRgba64(gainStorage, y, 0, pixels);
            for (var c = 0; c < gainChannels; c++)
            {
                for (var x = 0; x < pixels.Length; x++)
                {
                    samples[x] = (c switch { 0 => pixels[x].R, 1 => pixels[x].G, _ => pixels[x].B }) / 65535.0;
                }

                var destination = gains.Slice(c * row.Stride, row.Stride);
                for (var x = 0; x < left.Length; x++)
                {
                    var first = samples[left[x]];
                    destination[x] = first + ((samples[right[x]] - first) * columnWeights[x]);
                }

                destination[left.Length..].Clear();
            }
        }
    }

    // exp2(lerp(min, max, pow(g, 1 / gamma)) * weight), for the samples g between two rows of the gain map
    private static void ComputeFactors(ReadOnlySpan<double> top, ReadOnlySpan<double> bottom, double rowWeight, GainMapChannel channel, double weight, Span<double> factors)
    {
        var rowWeights = new Vector<double>(rowWeight);
        var minimum = new Vector<double>(channel.GainMapMin);
        var range = new Vector<double>(channel.GainMapMax - channel.GainMapMin);
        var weights = new Vector<double>(weight);

        // The inverse of a tiny gamma is infinite, which has no product with the logarithm of 1
        var hasGamma = channel.Gamma is not 1;
        var inverseGamma = new Vector<double>(Math.Min(1 / channel.Gamma, double.MaxValue));

        // A gain map of extreme parameters can make the factor overflow: a finite factor keeps a black pixel without
        // offset black (0 x infinity would be NaN)
        var largest = new Vector<double>(double.MaxValue);
        var ln2 = new Vector<double>(Ln2);
        for (var x = 0; x < factors.Length; x += Vector<double>.Count)
        {
            var first = new Vector<double>(top[x..]);
            var sample = first + ((new Vector<double>(bottom[x..]) - first) * rowWeights);
            if (hasGamma)
                sample = Vector.Exp(inverseGamma * Vector.Log(sample));

            var gain = (minimum + (range * sample)) * weights;
            Vector.Min(Vector.Exp(gain * ln2), largest).CopyTo(factors[x..]);
        }
    }

    // A component beyond the range of the pixels (an extreme gain) is clamped to it: the pixels are finite
    private static void ApplyFactors(Span<double> colors, ReadOnlySpan<double> factors, double baseOffset, double alternateOffset)
    {
        var baseOffsets = new Vector<double>(baseOffset);
        var alternateOffsets = new Vector<double>(alternateOffset);
        var minimum = new Vector<double>(-float.MaxValue);
        var maximum = new Vector<double>(float.MaxValue);
        for (var x = 0; x < colors.Length; x += Vector<double>.Count)
        {
            var values = colors[x..];
            var color = ((new Vector<double>(values) + baseOffsets) * new Vector<double>(factors[x..])) - alternateOffsets;
            Vector.Min(Vector.Max(color, minimum), maximum).CopyTo(values);
        }
    }

    private static void Multiply(double[] matrix, Span<double> red, Span<double> green, Span<double> blue)
    {
        for (var x = 0; x < red.Length; x += Vector<double>.Count)
        {
            var r = new Vector<double>(red[x..]);
            var g = new Vector<double>(green[x..]);
            var b = new Vector<double>(blue[x..]);
            ((r * matrix[0]) + (g * matrix[1]) + (b * matrix[2])).CopyTo(red[x..]);
            ((r * matrix[3]) + (g * matrix[4]) + (b * matrix[5])).CopyTo(green[x..]);
            ((r * matrix[6]) + (g * matrix[7]) + (b * matrix[8])).CopyTo(blue[x..]);
        }
    }

    private static void Store(RowBuffers row, Span<RgbaFloat> destination)
    {
        var pixels = row.BasePixels[..destination.Length];
        var red = row.GetColors(0)[..destination.Length];
        var green = row.GetColors(1)[..destination.Length];
        var blue = row.GetColors(2)[..destination.Length];
        for (var x = 0; x < destination.Length; x++)
        {
            destination[x] = new RgbaFloat((float)red[x], (float)green[x], (float)blue[x], pixels[x].A / 65535f);
        }
    }

    private static void GetNeighbors(double position, int count, out int first, out int second, out double weight)
    {
        if (position <= 0)
        {
            first = second = 0;
            weight = 0;
            return;
        }

        if (position >= count - 1)
        {
            first = second = count - 1;
            weight = 0;
            return;
        }

        first = (int)position;
        second = first + 1;
        weight = position - first;
    }

    // From the linear samples of a set of primaries to the linear samples of another one, through CIEXYZ of the profile
    // connection space (both matrices adapt their white to D50)
    private static double[] GetConversionMatrix(byte source, byte destination)
    {
        var from = GetToConnectionSpace(source);
        var to = ColorValueMatrix.FromRows(GetToConnectionSpace(destination)).Invert();
        var product = to.Multiply(ColorValueMatrix.FromRows(from));
        var result = new double[9];
        product.CopyTo(result);
        return result;
    }

    private static double[] GetToConnectionSpace(byte primaries)
    {
        var matrix = new double[9];
        if (!new CicpColorSpace(primaries, LinearTransfer, IsGray: false).TryGetToConnectionSpace(matrix))
            throw new UnsupportedImageFeatureException(string.Create(CultureInfo.InvariantCulture, $"The color primaries {primaries} do not define a color space."), ImageFormat.Unknown, "CICP color primaries without a color space");

        return matrix;
    }

    // Finds the recognized primaries that a profile of RGB colors has, and its conversion to linear light in them
    private static bool TryMatchPrimaries(IccProfile profile, out byte result, [NotNullWhen(true)] out IccPipeline? toLinear)
    {
        foreach (var primaries in RecognizedPrimaries)
        {
            var target = new CicpColorSpace(primaries, LinearTransfer, IsGray: false);
            toLinear = IccPipeline.Create(profile, target, IccRenderingIntent.RelativeColorimetric, blackPointCompensation: false);
            var fromLinear = IccPipeline.TryCreateFromConnectionSpace(profile, IccRenderingIntent.RelativeColorimetric) is null
                ? null
                : IccPipeline.Create(target, profile, IccRenderingIntent.RelativeColorimetric, blackPointCompensation: false);
            if (HasSamePrimaries(toLinear) && (fromLinear is null || HasSamePrimaries(fromLinear)))
            {
                result = primaries;
                return true;
            }
        }

        result = 0;
        toLinear = null;
        return false;
    }

    // The primaries and the white match when each of them converts to itself. Both directions are checked, since a
    // conversion clips the colors that are out of the gamut of its destination
    private static bool HasSamePrimaries(IccPipeline pipeline)
    {
        const double Tolerance = 0.01;
        Span<double> values = stackalloc double[IccPipeline.MaxChannels];
        for (var color = 0; color < 4; color++)
        {
            for (var c = 0; c < 3; c++)
            {
                values[c] = color is 3 || color == c ? 1 : 0;
            }

            pipeline.Apply(values);
            for (var c = 0; c < 3; c++)
            {
                var expected = color is 3 || color == c ? 1 : 0;
                if (Math.Abs(values[c] - expected) > Tolerance)
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The buffers of a worker: the row of the base image, the row of the gain map being read, the linear colors by
    /// component, the samples of the two rows of the gain map around the row at each column of the base image, and the
    /// factors of a channel. The values by column are padded to whole vectors.
    /// </summary>
    private ref struct RowBuffers
    {
        private readonly Span<double> _colors;

        public RowBuffers(Span<double> buffer, int width, int gainWidth, int gainChannels)
        {
            Stride = GetStride(width);
            var gains = gainChannels * Stride;
            _colors = buffer[..(3 * Stride)];
            TopGains = buffer.Slice(3 * Stride, gains);
            BottomGains = buffer.Slice((3 * Stride) + gains, gains);
            Factors = buffer.Slice((3 * Stride) + (2 * gains), Stride);
            var pixels = buffer[((4 * Stride) + (2 * gains))..];
            GainSamples = pixels[..gainWidth];
            GainPixels = unsafe(MemoryMarshal.Cast<double, Rgba64>(pixels.Slice(gainWidth, gainWidth)));
            BasePixels = unsafe(MemoryMarshal.Cast<double, Rgba64>(pixels.Slice(2 * gainWidth, width)));
        }

        public int Stride { get; }

        public Span<double> TopGains { get; private set; }

        public Span<double> BottomGains { get; private set; }

        public Span<double> Factors { get; }

        public Span<double> GainSamples { get; }

        public Span<Rgba64> GainPixels { get; }

        public Span<Rgba64> BasePixels { get; }

        /// <summary>Gets the number of values of the buffer of a worker: a pixel of 4 samples of 16 bits has the size of one.</summary>
        public static long GetLength(int width, int gainWidth, int gainChannels) => ((4L + (2 * gainChannels)) * GetStride(width)) + (2L * gainWidth) + width;

        public readonly Span<double> GetColors(int channel) => _colors.Slice(channel * Stride, Stride);

        public readonly Span<double> GetTopGains(int channel) => TopGains.Slice(channel * Stride, Stride);

        public readonly Span<double> GetBottomGains(int channel) => BottomGains.Slice(channel * Stride, Stride);

        public void SwapGainRows()
        {
            var top = TopGains;
            TopGains = BottomGains;
            BottomGains = top;
        }

        private static int GetStride(int width) => checked(width + Vector<double>.Count - 1) / Vector<double>.Count * Vector<double>.Count;
    }

    /// <summary>Converts the samples of the base image to linear light, and tells their primaries.</summary>
    private sealed class BaseLinearizer : IDisposable
    {
        private readonly double[]? _table;
        private readonly IccPipeline? _pipeline;
        private readonly bool _isGray;

        // The first stage of the profile for each 16-bit sample, or for the 8-bit samples when the pixels have no other ones
        private readonly bool _hasByteSamples;
        private readonly IccUInt16InputTables? _inputTables;

        private BaseLinearizer(byte primaries, double[] table)
        {
            Primaries = primaries;
            _table = table;
        }

        private BaseLinearizer(byte primaries, IccPipeline pipeline, Image image, bool isGray)
        {
            Primaries = primaries;
            _pipeline = pipeline;
            _isGray = isGray;
            _hasByteSamples = pipeline.HasInputCurves && image.PixelFormat is PixelFormat.Gray8 or PixelFormat.La16 or PixelFormat.Rgb24 or PixelFormat.Rgba32 or PixelFormat.Bgra32 or PixelFormat.Argb32 or PixelFormat.Abgr32;
            _inputTables = _hasByteSamples ? null : IccUInt16InputTables.Create(pipeline, (long)image.Width * image.Height, image.Owner.Scope);
        }

        public byte Primaries { get; }

        public static BaseLinearizer Create(Image image)
        {
            var metadata = image.Metadata;
            if (metadata.Cicp is { } cicp)
            {
                var primaries = cicp.ColorPrimaries is 2 ? (byte)1 : cicp.ColorPrimaries;
                var transfer = cicp.TransferCharacteristics is 2 ? (byte)13 : cicp.TransferCharacteristics;
                if (!CicpTransfer.IsSupported(transfer) || CicpTransfer.IsHdr(transfer))
                    throw new UnsupportedImageFeatureException(string.Create(CultureInfo.InvariantCulture, $"The gain map cannot be applied to a base image of the transfer characteristics {cicp.TransferCharacteristics}."), metadata.SourceFormat, "Gain map on a high dynamic range base image");

                if (!CicpPrimaries.IsSupported(primaries))
                    throw new UnsupportedImageFeatureException(string.Create(CultureInfo.InvariantCulture, $"The gain map cannot be applied to a base image of the color primaries {cicp.ColorPrimaries}."), metadata.SourceFormat, "Gain map on a base image of reserved primaries");

                return new BaseLinearizer(primaries, CicpTransfer.GetDecode16(transfer).ToArray());
            }

            if (metadata.IccProfile is { } profile)
                return CreateFromIccProfile(profile, image);

            var code = metadata.TransferFunction is ColorTransferFunction.Linear ? LinearTransfer : (byte)13;
            return new BaseLinearizer(1, CicpTransfer.GetDecode16(code).ToArray());
        }

        /// <summary>Converts a row, by component.</summary>
        public void Linearize(ReadOnlySpan<Rgba64> pixels, Span<double> red, Span<double> green, Span<double> blue)
        {
            // The values after the last pixel, up to a whole vector, are computed too: they are finite
            red[pixels.Length..].Clear();
            green[pixels.Length..].Clear();
            blue[pixels.Length..].Clear();
            if (_table is { } table)
            {
                for (var x = 0; x < pixels.Length; x++)
                {
                    var pixel = pixels[x];
                    red[x] = table[pixel.R];
                    green[x] = table[pixel.G];
                    blue[x] = table[pixel.B];
                }

                return;
            }

            const int BatchSize = IccPipeline.BatchSize;
            var pipeline = _pipeline!;
            var channels = _isGray ? 1 : 3;
            var firstStage = _hasByteSamples || _inputTables is not null ? 1 : 0;
            Span<double> components = stackalloc double[IccPipeline.MaxChannels * BatchSize];
            components.Clear();
            for (var start = 0; start < pixels.Length; start += BatchSize)
            {
                var batch = pixels.Slice(start, Math.Min(BatchSize, pixels.Length - start));
                for (var c = 0; c < channels; c++)
                {
                    LoadBatch(batch, c, components.Slice(c * BatchSize, batch.Length));
                }

                pipeline.ApplyBatch(components, batch.Length, firstStage, pipeline.StageCount);
                components[..batch.Length].CopyTo(red[start..]);
                components.Slice(_isGray ? 0 : BatchSize, batch.Length).CopyTo(green[start..]);
                components.Slice(_isGray ? 0 : 2 * BatchSize, batch.Length).CopyTo(blue[start..]);
            }
        }

        /// <summary>Checks the work of the ICC profile of the base image (<see cref="IccPipeline.EnsureWithinBudget"/>).</summary>
        public void EnsureWithinBudget(long colors) => _pipeline?.EnsureWithinBudget(colors);

        public void Dispose() => _inputTables?.Dispose();

        private void LoadBatch(ReadOnlySpan<Rgba64> pixels, int channel, Span<double> values)
        {
            if (_hasByteSamples)
            {
                var table = _pipeline!.ByteInputTables![channel];
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = table[GetSample(pixels[i], channel) >> 8];
                }
            }
            else if (_inputTables is not null)
            {
                var table = _inputTables.GetTable(channel);
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = table[GetSample(pixels[i], channel)];
                }
            }
            else
            {
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = GetSample(pixels[i], channel) / 65535.0;
                }
            }
        }

        private static ushort GetSample(Rgba64 pixel, int channel) => channel switch
        {
            0 => pixel.R,
            1 => pixel.G,
            _ => pixel.B,
        };

        private static BaseLinearizer CreateFromIccProfile(IccProfile profile, Image image)
        {
            var format = image.Metadata.SourceFormat;
            if (PixelFormats.IsGrayscale(image.PixelFormat))
            {
                if (profile.ColorSpace != IccProfileColorSpace.Gray)
                    throw new UnsupportedImageFeatureException("The gain map cannot be applied to a grayscale base image whose ICC profile is not a grayscale one.", format, "Gain map on a base image of this ICC profile");

                // A gray profile gives the lightness of its white: the result is gray in the sRGB primaries
                return new BaseLinearizer(1, IccPipeline.Create(profile, new CicpColorSpace(1, LinearTransfer, IsGray: true), IccRenderingIntent.RelativeColorimetric, blackPointCompensation: false), image, isGray: true);
            }

            if (profile.ColorSpace != IccProfileColorSpace.Rgb)
                throw new UnsupportedImageFeatureException($"The gain map cannot be applied to a base image whose ICC profile describes {profile.ColorSpace} colors.", format, "Gain map on a base image of this ICC profile");

            if (!TryMatchPrimaries(profile, out var primaries, out var toLinear))
                throw new UnsupportedImageFeatureException("The gain map cannot be applied to a base image whose ICC profile does not have the primaries of sRGB, Display P3, DCI-P3 or BT.2020.", format, "Gain map on a base image of this ICC profile");

            return new BaseLinearizer(primaries, toLinear, image, isGray: false);
        }
    }
}
