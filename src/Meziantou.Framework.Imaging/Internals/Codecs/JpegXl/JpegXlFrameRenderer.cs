using System.Numerics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Turns the decoded frames of an image into the images that are shown (ISO/IEC 18181-1, annexes F and K): the color
/// transform of each frame, its blending with one of the four reference frames, at its position on the image, and the
/// reference frames that the following frames use.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// Samples are floating-point values where 1 is the largest value of an integer sample; blending happens in the color
/// encoding of the image, on encoded samples.
/// </description></item>
/// <item><description>
/// A frame that is not the last one and that has no duration, or that names a slot, is kept as a reference: before its
/// color transform when it says so (the patches of later frames copy from it), otherwise once it is blended, at the size
/// of the image. Outside its rectangle, a blended frame shows the reference it is blended with, or zeros.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class JpegXlFrameRenderer : IDisposable
{
    private const int ReferenceCount = 4;

    // The units (WorkBudget) of a sample of the canvas that a frame smaller than the image is blended on
    private const int UnitsPerCanvasSample = 1;

    // The rows that a band of the color transform has at least
    private const int MinRowsPerBand = 8;

    private readonly JpegXlImageHeader _image;
    private readonly WorkBudget _work;
    private readonly AllocationScope _scope;
    private readonly CancellationToken _cancellationToken;
    private readonly JpegXlImageBuffer?[] _references = new JpegXlImageBuffer?[ReferenceCount];
    private readonly JpegXlImageBuffer?[] _lfFrames = new JpegXlImageBuffer?[ReferenceCount];
    private readonly JpegXlOutputColor? _outputColor;
    private readonly int _extraChannelCount;
    private readonly float[]?[] _upsamplingKernels = new float[]?[3];
    private readonly int _maxDegreeOfParallelism;

    /// <param name="image">The image header.</param>
    /// <param name="iccOutput">The color space of the ICC profile the samples of an XYB image are rendered to, or <see langword="null"/> for the color encoding of the image.</param>
    /// <param name="work">The budget of the work that the input repeats.</param>
    /// <param name="scope">The scope of the samples and of the working memory.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    /// <param name="maxDegreeOfParallelism">The largest number of row bands converted at the same time (<see cref="ImageConfiguration.MaxDegreeOfParallelism"/>): the samples do not depend on it.</param>
    public JpegXlFrameRenderer(JpegXlImageHeader image, JpegXlIccOutput? iccOutput, WorkBudget work, AllocationScope scope, CancellationToken cancellationToken, int maxDegreeOfParallelism = 1)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(scope);
        _maxDegreeOfParallelism = maxDegreeOfParallelism;
        _image = image;
        _work = work;
        _scope = scope;
        _cancellationToken = cancellationToken;
        _extraChannelCount = image.ExtraChannels.Length;
        _outputColor = image.IsXybEncoded ? JpegXlOutputColor.Create(image, iccOutput) : null;
    }

    /// <summary>Gets the number of color channels of the images that are shown: one for a grayscale image.</summary>
    public int OutputColorChannelCount => _image.ColorEncoding.IsGray ? 1 : 3;

    /// <summary>Gets the LF frame that holds the LF image of the frames of a level: the one of the level above.</summary>
    /// <param name="level">The level of the frame that uses it: 0 for a frame that is not an LF frame.</param>
    public JpegXlImageBuffer? GetLfFrame(int level) => (uint)level < ReferenceCount ? _lfFrames[level] : null;

    /// <summary>Determines whether a frame is combined with a reference frame, or does not cover the image.</summary>
    public static bool NeedsBlending(JpegXlFrameHeader frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!frame.IsRegular)
            return false;

        // A frame that covers the image but extends beyond it is cropped to the image
        if (!frame.IsFullFrame || !frame.IsImageArea)
            return true;

        if (frame.Blending.Mode != JpegXlBlendingInfo.ModeReplace)
            return true;

        foreach (var blending in frame.ExtraChannelBlending)
        {
            if (blending.Mode != JpegXlBlendingInfo.ModeReplace)
                return true;
        }

        return false;
    }

    /// <summary>Determines whether a later frame can refer to a frame.</summary>
    public static bool CanBeReferenced(JpegXlFrameHeader frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return !frame.IsLast && frame.Type != JpegXlFrameHeader.TypeLf && (frame.Duration == 0 || frame.SaveAsReference != 0);
    }

    /// <summary>Renders a decoded frame.</summary>
    /// <param name="decoded">The samples of the frame; the color channels of a VarDCT frame are taken from it.</param>
    /// <param name="frame">The header of the frame.</param>
    /// <param name="isDisplayed">Whether the frame is shown.</param>
    /// <param name="visibleFrameIndex">The number of frames that are shown up to this one, this one included: a seed of the noise.</param>
    /// <param name="invisibleFrameIndex">The number of frames that are not shown since the last frame that is shown, this one included.</param>
    /// <param name="isIntermediate">Whether the samples are those of a part of the sections of the frame: the frame is then not kept for the frames that refer to it.</param>
    /// <param name="layerCapture">Called with the samples of a regular frame after its color transform, before it is blended, at the size of the frame; the buffer is only valid during the call.</param>
    /// <param name="defersColorTransform">
    /// Whether the color transform of an image that is only written may be left to the caller
    /// (<see cref="JpegXlImageBuffer.PendingRowTransform"/>): the samples of a large image, which are larger than the caches of the
    /// processor, are then read once.
    /// </param>
    /// <returns>The image to show, of the size of the image, which the caller disposes; <see langword="null"/> when the frame is not shown.</returns>
    public JpegXlImageBuffer? Render(JpegXlDecodedFrame decoded, JpegXlFrameHeader frame, bool isDisplayed, uint visibleFrameIndex, uint invisibleFrameIndex, bool isIntermediate = false, Action<JpegXlImageBuffer>? layerCapture = null, bool defersColorTransform = false)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        ArgumentNullException.ThrowIfNull(frame);

        // An intermediate rendering of a frame is shown and forgotten: the frames that follow refer to the complete frame
        var canBeReferenced = CanBeReferenced(frame) && !isIntermediate;
        JpegXlImageBuffer? owned = null;
        try
        {
            // Patches and splines belong to the samples the frame stores: they are drawn before the frame is upsampled
            var deferUpsampling = frame.Upsampling != 1 && (decoded.Patches is not null || decoded.Splines is not null);
            var buffer = owned = CreateFrameBuffer(decoded, frame, deferUpsampling);
            decoded.Patches?.Apply(_image, buffer, _references, _cancellationToken);
            decoded.Splines?.Draw(buffer, decoded.BaseCorrelationX, decoded.BaseCorrelationB, _work, _cancellationToken);
            if (deferUpsampling)
            {
                var upsampled = Upsample(buffer, frame);
                owned = upsampled;
                buffer.Dispose();
                buffer = upsampled;
            }

            if (decoded.NoiseStrengths is { } noiseStrengths)
            {
                if (buffer.ColorChannelCount != 3)
                    throw JpegXlFormat.Invalid("a frame without three color channels has noise.");

                JpegXlNoise.Apply(buffer, noiseStrengths, (int)frame.GroupDimension, visibleFrameIndex, invisibleFrameIndex, decoded.BaseCorrelationX, decoded.BaseCorrelationB, _maxDegreeOfParallelism, _scope, _cancellationToken);
            }

            if (frame.Type == JpegXlFrameHeader.TypeLf)
            {
                // An LF frame is the LF image of the frames of the level below: its samples before the color transform
                if (buffer.ColorChannelCount != 3)
                    throw JpegXlFormat.Invalid("an LF frame does not have three color channels.");

                owned = null;
                _lfFrames[frame.LfLevel - 1]?.Dispose();
                _lfFrames[frame.LfLevel - 1] = buffer;
                return null;
            }

            if (canBeReferenced && frame.SaveBeforeColorTransform)
            {
                SetReference(frame.SaveAsReference, buffer.Clone(_scope));
            }

            if (defersColorTransform && isDisplayed && !canBeReferenced && layerCapture is null && !NeedsBlending(frame))
            {
                if (buffer.ColorChannelCount == 3)
                {
                    var pending = buffer;
                    buffer.PendingRowTransform = y => ConvertRow(pending, frame, y);
                }

                buffer.IsBeforeColorTransform = false;
            }
            else
            {
                ApplyColorTransform(buffer, frame);
            }

            if (frame.IsRegular)
            {
                layerCapture?.Invoke(buffer);
            }

            if (NeedsBlending(frame))
            {
                if (!isDisplayed)
                {
                    if (canBeReferenced && TryBlendInReference(buffer, frame))
                        return null;

                    // The canvas has the size of the image, whatever the one of the frame
                    _work.Charge(Math.Max(0, ((long)_image.Width * _image.Height) - ((long)buffer.Width * buffer.Height)) * (OutputColorChannelCount + _extraChannelCount) * UnitsPerCanvasSample);
                }

                var canvas = Blend(buffer, frame);
                owned = canvas;
                buffer.Dispose();
                buffer = canvas;
            }

            if (canBeReferenced && !frame.SaveBeforeColorTransform)
            {
                if (isDisplayed)
                {
                    SetReference(frame.SaveAsReference, buffer.Clone(_scope));
                }
                else
                {
                    owned = null;
                    SetReference(frame.SaveAsReference, buffer);
                }
            }

            if (!isDisplayed)
                return null;

            if (buffer.Width != (int)_image.Width || buffer.Height != (int)_image.Height)
                throw JpegXlFormat.Invalid("a frame that is shown does not have the size of the image.");

            owned = null;
            return buffer;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    /// <summary>Prepares the patches of a frame without extra channels to be blended row by row, before the color transform (<see cref="ConvertRow(JpegXlFrameHeader, Span{float}, Span{float}, Span{float})"/>).</summary>
    /// <param name="patches">The patches.</param>
    /// <param name="frame">The header of the frame.</param>
    /// <returns>The rows, which the caller disposes.</returns>
    public JpegXlPatchDictionary.RowPatches CreatePatchRows(JpegXlPatchDictionary patches, JpegXlFrameHeader frame)
    {
        ArgumentNullException.ThrowIfNull(patches);
        ArgumentNullException.ThrowIfNull(frame);
        return patches.CreateRows((int)frame.Width, (int)frame.Height, _references);
    }

    /// <summary>
    /// Renders the LF image of a frame (<see cref="JpegXlFrameDecoder.DecodeLfImage"/>): its color transform only. The frame
    /// is the only one that is shown, as it is: it is neither blended nor kept as a reference. Its patches, which only add
    /// samples, are added to it.
    /// </summary>
    /// <param name="decoded">The LF image; its planes are taken from it.</param>
    /// <param name="frame">The header of the frame.</param>
    /// <returns>The image at 1/8 of the size of the frame, which the caller disposes.</returns>
    public JpegXlImageBuffer RenderLfImage(JpegXlDecodedFrame decoded, JpegXlFrameHeader frame)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        ArgumentNullException.ThrowIfNull(frame);
        var buffer = new JpegXlImageBuffer(decoded.GetPlaneWidth(0), decoded.GetPlaneHeight(0), colorChannelCount: 3, extraChannelCount: 0) { IsBeforeColorTransform = true };
        try
        {
            for (var c = 0; c < 3; c++)
            {
                buffer.Adopt(c, decoded.DetachPlane(c), decoded.GetPlaneWidth(c));
            }

            decoded.Patches?.ApplyToLfImage(buffer, (int)frame.Width, (int)frame.Height, _references, _cancellationToken);
            ApplyColorTransform(buffer, frame);
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    /// <summary>Gets the LF frame of the lowest level that was decoded, the most detailed one, and its level.</summary>
    public JpegXlImageBuffer? GetMostDetailedLfFrame(out int level)
    {
        for (level = 1; level <= ReferenceCount; level++)
        {
            if (_lfFrames[level - 1] is { } buffer)
                return buffer;
        }

        return null;
    }

    /// <summary>Gathers the samples of an LF frame of which a part is decoded; the frame is not kept for the frames of the level below.</summary>
    /// <param name="decoded">The samples of the frame; its planes are taken from it.</param>
    /// <param name="frame">The header of the frame.</param>
    /// <returns>The LF image of the frames of the level below, which the caller disposes.</returns>
    public JpegXlImageBuffer RenderIncompleteLfFrame(JpegXlDecodedFrame decoded, JpegXlFrameHeader frame)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        ArgumentNullException.ThrowIfNull(frame);
        return CreateFrameBuffer(decoded, frame, deferUpsampling: false);
    }

    /// <summary>
    /// Renders the image from one of its LF frames, before the frame that is shown is received: the LF image is upsampled by 8
    /// for each level, then converted to the color encoding of the image. The image is opaque.
    /// </summary>
    /// <param name="lfFrame">The samples of the LF frame.</param>
    /// <param name="level">The level of the LF frame: 1 for an image at one eighth of the size.</param>
    /// <param name="frame">A frame of the image, which tells its color transform.</param>
    /// <returns>The image, which the caller disposes, or <see langword="null"/> when the LF frame does not have the size of one of the image.</returns>
    public JpegXlImageBuffer? RenderLfFrame(JpegXlImageBuffer lfFrame, int level, JpegXlFrameHeader frame)
    {
        ArgumentNullException.ThrowIfNull(lfFrame);
        ArgumentNullException.ThrowIfNull(frame);
        if (lfFrame.ColorChannelCount != 3 || lfFrame.Width != GetLength(_image.Width, level) || lfFrame.Height != GetLength(_image.Height, level))
            return null;

        JpegXlImageBuffer? owned = null;
        try
        {
            var kernels = GetKernels(8);
            var source = lfFrame;
            for (var target = level - 1; target >= 0; target--)
            {
                var buffer = new JpegXlImageBuffer(GetLength(_image.Width, target), GetLength(_image.Height, target), colorChannelCount: 3, target == 0 ? _extraChannelCount : 0);
                try
                {
                    for (var c = 0; c < 3; c++)
                    {
                        buffer.Allocate(c, _scope);
                        JpegXlUpsampler.Upsample(source.GetPlane(c), source.GetStride(c), source.Width, source.Height, 8, kernels, buffer.GetRow(c, 0, buffer.Height), buffer.Width, buffer.Height, _cancellationToken);
                    }
                }
                catch
                {
                    buffer.Dispose();
                    throw;
                }

                owned?.Dispose();
                source = owned = buffer;
            }

            var result = owned!;
            for (var i = 0; i < _extraChannelCount; i++)
            {
                result.Allocate(3 + i, _scope);
                result.GetRow(3 + i, 0, result.Height).Fill(_image.ExtraChannels[i].Type == JpegXlExtraChannelInfo.TypeAlpha ? 1f : 0f);
            }

            ApplyColorTransform(result, frame);
            owned = null;
            return result;
        }
        finally
        {
            owned?.Dispose();
        }

        static int GetLength(uint length, int level) => (int)((length + (1UL << (3 * level)) - 1) >> (3 * level));
    }

    public void Dispose()
    {
        for (var i = 0; i < _references.Length; i++)
        {
            _references[i]?.Dispose();
            _references[i] = null;
            _lfFrames[i]?.Dispose();
            _lfFrames[i] = null;
        }
    }

    private void SetReference(int slot, JpegXlImageBuffer buffer)
    {
        _references[slot]?.Dispose();
        _references[slot] = buffer;
    }

    /// <summary>
    /// Gathers the samples of a frame, at the size of the frame: the color channels of a VarDCT frame as they are, the
    /// Modular channels scaled by their depth; a channel that the frame stores at a lower resolution is upsampled.
    /// </summary>
    /// <param name="decoded">The decoded frame.</param>
    /// <param name="frame">The frame header.</param>
    /// <param name="deferUpsampling">Whether the samples are left at the size the frame stores: every channel then has that size.</param>
    private JpegXlImageBuffer CreateFrameBuffer(JpegXlDecodedFrame decoded, JpegXlFrameHeader frame, bool deferUpsampling)
    {
        var codedWidth = (int)frame.CodedWidth;
        var codedHeight = (int)frame.CodedHeight;
        var width = deferUpsampling ? codedWidth : (int)frame.Width;
        var height = deferUpsampling ? codedHeight : (int)frame.Height;
        var upsampling = deferUpsampling ? 1 : frame.Upsampling;
        var colorChannelCount = decoded.HasPlanes ? 3 : decoded.ModularColorChannelCount;
        JpegXlImageBuffer? owned = null;
        try
        {
            var buffer = owned = new JpegXlImageBuffer(width, height, colorChannelCount, _extraChannelCount) { IsBeforeColorTransform = true };
            if (decoded.HasPlanes)
            {
                for (var c = 0; c < 3; c++)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    AddColorPlane(buffer, c, decoded.DetachPlane(c), decoded.GetPlaneWidth(c), codedWidth, codedHeight, upsampling);
                }
            }
            else if (colorChannelCount != 0)
            {
                AddModularColorChannels(decoded, frame, buffer, codedWidth, codedHeight, upsampling);
            }

            for (var i = 0; i < _extraChannelCount; i++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var channel = colorChannelCount + i;
                buffer.Allocate(channel, _scope);
                AddModularChannel(decoded.Modular.Channels[decoded.ModularColorChannelCount + i], buffer, channel, _image.ExtraChannels[i].BitDepth, deferUpsampling ? 1 : frame.ExtraChannelUpsampling[i]);
            }

            owned = null;
            return buffer;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    /// <summary>Upsamples every channel of a buffer that has the size the frame stores to the size of the frame.</summary>
    private JpegXlImageBuffer Upsample(JpegXlImageBuffer source, JpegXlFrameHeader frame)
    {
        JpegXlImageBuffer? owned = null;
        try
        {
            var buffer = owned = new JpegXlImageBuffer((int)frame.Width, (int)frame.Height, source.ColorChannelCount, source.ChannelCount - source.ColorChannelCount) { IsBeforeColorTransform = source.IsBeforeColorTransform };
            var kernels = GetKernels(frame.Upsampling);
            for (var c = 0; c < source.ChannelCount; c++)
            {
                buffer.Allocate(c, _scope);
                JpegXlUpsampler.Upsample(source.GetPlane(c), source.GetStride(c), source.Width, source.Height, frame.Upsampling, kernels, buffer.GetRow(c, 0, buffer.Height), buffer.Width, buffer.Height, _cancellationToken);
                source.Release(c);
            }

            owned = null;
            return buffer;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    /// <summary>Gives a color channel, at the resolution the frame stores, to the buffer: as it is, or upsampled.</summary>
    private void AddColorPlane(JpegXlImageBuffer buffer, int channel, Av1PooledArray<float> samples, int stride, int codedWidth, int codedHeight, int upsampling)
    {
        if (upsampling == 1)
        {
            buffer.Adopt(channel, samples, stride);
            return;
        }

        using (samples)
        {
            buffer.Allocate(channel, _scope);
            JpegXlUpsampler.Upsample(samples.Span, stride, codedWidth, codedHeight, upsampling, GetKernels(upsampling), buffer.GetRow(channel, 0, buffer.Height), buffer.Width, buffer.Height, _cancellationToken);
        }
    }

    /// <summary>
    /// Converts the color channels of a Modular frame to floating-point samples: integers scaled by their depth, or, for an
    /// image stored in XYB, the channels Y, X and B minus Y, scaled by the factors of the LF dequantization. The restoration
    /// filters of the frame are applied before the samples are upsampled.
    /// </summary>
    private void AddModularColorChannels(JpegXlDecodedFrame decoded, JpegXlFrameHeader frame, JpegXlImageBuffer buffer, int codedWidth, int codedHeight, int upsampling)
    {
        var count = decoded.ModularColorChannelCount;
        var filter = frame.RestorationFilter;
        var isFiltered = filter.IsGaborEnabled || filter.EpfIterations != 0;
        if (isFiltered && count != 3)
            throw JpegXlFormat.Unsupported("The JPEG XL image has a grayscale Modular frame with restoration filters, which is not implemented yet.", "restoration filters on a grayscale Modular frame");

        var planes = new Av1PooledArray<float>?[count];
        try
        {
            var length = codedWidth * codedHeight;
            for (var c = 0; c < count; c++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                planes[c] = Av1PooledArray<float>.Rent(_scope, length, clear: false);
                var target = planes[c]!.Span[..length];
                if (_image.IsXybEncoded)
                {
                    var factor = decoded.LfQuant[c];
                    var source = decoded.Modular.Channels[c < 2 ? 1 - c : 2].Samples;
                    if (c == 2)
                    {
                        var luma = decoded.Modular.Channels[0].Samples;
                        for (var i = 0; i < length; i++)
                        {
                            target[i] = (source[i] + luma[i]) * factor;
                        }
                    }
                    else
                    {
                        for (var i = 0; i < length; i++)
                        {
                            target[i] = source[i] * factor;
                        }
                    }
                }
                else
                {
                    _image.BitDepth.ToSingle(decoded.Modular.Channels[c].Samples[..length], target);
                }
            }

            if (isFiltered)
            {
                ReadOnlySpan<Av1PooledArray<float>> filtered = [planes[0]!, planes[1]!, planes[2]!];
                var bands = JpegXlRestorationFilters.GetBandCount(codedWidth, codedHeight, _maxDegreeOfParallelism);
                if (filter.IsGaborEnabled)
                {
                    JpegXlRestorationFilters.ApplyGaborish(filtered, codedWidth, codedWidth, codedHeight, filter, bands, _scope, _cancellationToken);
                }

                if (filter.EpfIterations > 0)
                {
                    var blocksWide = (codedWidth + 7) / 8;
                    var blocksHigh = (codedHeight + 7) / 8;
                    using var inverseSigma = Av1PooledArray<float>.Rent(_scope, (long)blocksWide * blocksHigh, clear: false);
                    var blocks = inverseSigma.Span[..(blocksWide * blocksHigh)];
                    blocks.Fill(JpegXlRestorationFilters.GetModularInverseSigma(filter));
                    JpegXlRestorationFilters.ApplyEdgePreservingFilter(filtered, codedWidth, codedWidth, codedHeight, filter, blocks, blocksWide, bands, _scope, _cancellationToken);
                }
            }

            for (var c = 0; c < count; c++)
            {
                var plane = planes[c]!;
                planes[c] = null;
                AddColorPlane(buffer, c, plane, codedWidth, codedWidth, codedHeight, upsampling);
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

    /// <summary>Converts a Modular channel to floating-point samples, upsampled to the size of the frame.</summary>
    private void AddModularChannel(JpegXlModularChannel source, JpegXlImageBuffer buffer, int channel, JpegXlBitDepth depth, int upsampling)
    {
        if (upsampling == 1)
        {
            Convert(source, buffer, channel, depth);
            return;
        }

        using var samples = Av1PooledArray<float>.Rent(_scope, (long)source.Width * source.Height, clear: false);
        var values = samples.Span[..(source.Width * source.Height)];
        depth.ToSingle(source.Samples[..values.Length], values);

        JpegXlUpsampler.Upsample(values, source.Width, source.Width, source.Height, upsampling, GetKernels(upsampling), buffer.GetRow(channel, 0, buffer.Height), buffer.Width, buffer.Height, _cancellationToken);
    }

    private float[] GetKernels(int factor)
    {
        var index = BitOperations.Log2((uint)factor) - 1;
        return _upsamplingKernels[index] ??= JpegXlUpsampler.CreateKernels(factor, _image.TransformData);
    }

    private static void Convert(JpegXlModularChannel source, JpegXlImageBuffer buffer, int channel, JpegXlBitDepth depth)
    {
        for (var y = 0; y < buffer.Height; y++)
        {
            var output = buffer.GetRow(channel, y);
            depth.ToSingle(source.GetRow(y)[..output.Length], output);
        }
    }

    /// <summary>
    /// Converts the color channels of a frame to the color encoding of the image, in place: from XYB, or from YCbCr. A
    /// grayscale image has its samples in the first channel afterwards.
    /// </summary>
    private void ApplyColorTransform(JpegXlImageBuffer buffer, JpegXlFrameHeader frame)
    {
        buffer.IsBeforeColorTransform = false;
        if (buffer.ColorChannelCount != 3)
            return;

        // Each row is converted on its own: a large frame is converted by bands of rows, at the same time
        var workers = RowBands.GetWorkerCount(new Size(buffer.Width, buffer.Height), _maxDegreeOfParallelism);
        var bands = RowBands.GetBandCount(buffer.Height / MinRowsPerBand, workers);
        if (bands == 1)
        {
            ConvertRows(buffer, frame, 0, buffer.Height);
            return;
        }

        RowBands.RunParallelInItemOrder(bands, workers, (band, _) => ConvertRows(buffer, frame, RowBands.GetBandStart(buffer.Height, band, bands), RowBands.GetBandStart(buffer.Height, band + 1, bands)));
    }

    private void ConvertRows(JpegXlImageBuffer buffer, JpegXlFrameHeader frame, int start, int end)
    {
        for (var y = start; y < end; y++)
        {
            if (((y - start) & 63) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            ConvertRow(buffer, frame, y);
        }
    }

    private void ConvertRow(JpegXlImageBuffer buffer, JpegXlFrameHeader frame, int y) => ConvertRow(frame, buffer.GetRow(0, y), buffer.GetRow(1, y), buffer.GetRow(2, y));

    /// <summary>
    /// Converts a row of the three color channels of a frame to the color encoding of the image, in place. The gray samples of a
    /// grayscale image are in the first channel afterwards. Several threads may convert different rows at the same time.
    /// </summary>
    public void ConvertRow(JpegXlFrameHeader frame, Span<float> first, Span<float> second, Span<float> third)
    {
        var isGray = _image.ColorEncoding.IsGray;
        if (_outputColor is not null)
        {
            _outputColor.Apply(first, second, third);
        }
        else if (frame.IsYCbCr)
        {
            JpegXlColorTransform.YCbCrToRgb(first, second, third);
            if (isGray)
            {
                second.CopyTo(first);
            }
        }
        else if (isGray)
        {
            // Three channels without a color transform: the gray samples are the second one
            second.CopyTo(first);
        }
    }

    /// <summary>Places a frame on the image: the reference frames it is blended with fill the image, then the frame is blended over its rectangle.</summary>
    private JpegXlImageBuffer Blend(JpegXlImageBuffer frameBuffer, JpegXlFrameHeader frame)
    {
        var imageWidth = (int)_image.Width;
        var imageHeight = (int)_image.Height;
        var colorCount = OutputColorChannelCount;
        var channelCount = colorCount + _extraChannelCount;
        JpegXlImageBuffer? owned = null;
        try
        {
            var canvas = owned = new JpegXlImageBuffer(imageWidth, imageHeight, colorCount, _extraChannelCount);
            // A codestream may declare up to 4096 extra channels: only small counts take the stack, larger ones are charged to the scope
            using var sourcesRental = channelCount <= JpegXlFormat.MaxStackChannels ? null : Av1PooledArray<int>.Rent(_scope, channelCount, clear: false);
            Span<int> sources = sourcesRental is null ? stackalloc int[channelCount] : sourcesRental.Span;
            for (var c = 0; c < channelCount; c++)
            {
                // Each extra channel is blended with its own reference frame
                var source = c < colorCount ? frame.Blending.Source : frame.ExtraChannelBlending[c - colorCount].Source;
                sources[c] = source;
                canvas.Allocate(c, _scope);
                var reference = _references[source];
                if (reference is null)
                {
                    for (var y = 0; y < imageHeight; y++)
                    {
                        canvas.GetRow(c, y).Clear();
                    }

                    continue;
                }

                if (reference.IsBeforeColorTransform && c < colorCount && (_image.IsXybEncoded || reference.ColorChannelCount != colorCount))
                    throw JpegXlFormat.Invalid("a frame is blended with a reference frame that was kept before its color transform.");

                if (reference.Width < imageWidth || reference.Height < imageHeight)
                    throw JpegXlFormat.Invalid("a frame is blended with a reference frame that is smaller than the image.");

                var referenceChannel = c < colorCount ? c : reference.ColorChannelCount + (c - colorCount);
                for (var y = 0; y < imageHeight; y++)
                {
                    reference.GetRow(referenceChannel, y)[..imageWidth].CopyTo(canvas.GetRow(c, y));
                }
            }

            BlendOnCanvas(canvas, frameBuffer, frame);
            owned = null;
            return canvas;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    /// <summary>
    /// Blends a frame that is not shown in the reference frame it is saved to, when it is also the one that every channel is
    /// blended with: a file may add many small layers one after the other, and the image is not copied for each of them.
    /// </summary>
    /// <returns><see langword="false"/> when the frame needs a canvas of its own (<see cref="Blend"/>).</returns>
    private bool TryBlendInReference(JpegXlImageBuffer frameBuffer, JpegXlFrameHeader frame)
    {
        var slot = frame.SaveAsReference;
        if (_references[slot] is not { } reference || frame.SaveBeforeColorTransform
            || reference.IsBeforeColorTransform || reference.ColorChannelCount != OutputColorChannelCount
            || reference.Width != (int)_image.Width || reference.Height != (int)_image.Height
            || frame.Blending.Source != slot || frame.ExtraChannelBlending.Any(blending => blending.Source != slot))
        {
            return false;
        }

        BlendOnCanvas(reference, frameBuffer, frame);
        return true;
    }

    /// <summary>Blends a frame over its rectangle of a canvas of the size of the image, which holds what the frame is blended with.</summary>
    private void BlendOnCanvas(JpegXlImageBuffer canvas, JpegXlImageBuffer frameBuffer, JpegXlFrameHeader frame)
    {
        var colorCount = OutputColorChannelCount;
        var channelCount = colorCount + _extraChannelCount;

        // The part of the frame that is on the image
        var left = Math.Max(0, frame.X0);
        var top = Math.Max(0, frame.Y0);
        var right = (int)Math.Min(canvas.Width, (long)frame.X0 + frameBuffer.Width);
        var bottom = (int)Math.Min(canvas.Height, (long)frame.Y0 + frameBuffer.Height);
        if (right <= left || bottom <= top)
            return;

        var width = right - left;
        using var scratch = Av1PooledArray<float>.Rent(_scope, (long)channelCount * width, clear: false);
        using var blendingsRental = 1 + _extraChannelCount <= JpegXlFormat.MaxStackChannels ? null : Av1PooledArray<JpegXlChannelBlending>.Rent(_scope, 1 + _extraChannelCount);
        Span<JpegXlChannelBlending> blendings = blendingsRental is null ? stackalloc JpegXlChannelBlending[1 + _extraChannelCount] : blendingsRental.Span;
        blendings[0] = JpegXlChannelBlending.FromFrame(frame.Blending);
        for (var i = 0; i < _extraChannelCount; i++)
        {
            blendings[1 + i] = JpegXlChannelBlending.FromFrame(frame.ExtraChannelBlending[i]);
        }

        for (var y = top; y < bottom; y++)
        {
            if ((y & 63) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            JpegXlBlending.BlendRow(_image, canvas, left, y, frameBuffer, left - frame.X0, y - frame.Y0, width, colorCount, blendings, scratch.Span);
        }
    }
}
