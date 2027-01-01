using System.Runtime.InteropServices;
using System.Text;
using System.Runtime.Intrinsics;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The JPEG XL pixel decoder: decodes the sections of each frame that <see cref="JpegXlStructureParser"/> hands over and
/// writes the displayed frames to a <see cref="DecodedFrameSink"/>, in the default pixel format of the image.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// A frame of integer samples that is shown as it is stored is written without any floating-point computation. Every
/// other frame (a frame coded with VarDCT, a frame that is blended, a frame that later frames refer to) goes through
/// <see cref="JpegXlFrameRenderer"/>, on floating-point samples that are rounded to the depth of the pixel format.
/// </description></item>
/// <item><description>
/// Samples: integer samples of 8 or 16 bits are stored as they are; the other depths are scaled exactly to 8 bits (below 8)
/// or 16 bits, <c>(v * targetMax + max / 2) / max</c>; a sample outside the range of its depth is clamped. The alpha
/// channel is the first extra channel of that type; the other extra channels are decoded and dropped.
/// </description></item>
/// <item><description>
/// Premultiplied alpha: the colors are divided by the alpha of their pixel once the frame is composited, in the color
/// encoding of the image (<see cref="Unpremultiply"/>).
/// </description></item>
/// <item><description>
/// A still image ends with the input, not with its frame: metadata boxes may follow the codestream.
/// </description></item>
/// <item><description>
/// Scaled decoding (<see cref="ImageDecodeRequest.ScaleDenominator"/>, <see cref="ImageDecodeRequest.TargetSize"/>): a
/// still image without extra channels whose only frame that is shown is a VarDCT frame of 4:4:4 samples that covers the
/// image, without splines, noise, upsampling or LF frame, and whose patches only add samples, is decoded at 1/8 of its
/// size from the LF image of its frame (<see cref="JpegXlFrameDecoder.DecodeLfImage"/>): one pixel per block of 8x8
/// pixels, close to their mean, without reading the HF coefficients. The sink is created with that frame, once it is known whether it is such a frame;
/// another image is decoded at full size for a target size, and is rejected for an exact scale. Readers decode at full
/// resolution.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class JpegXlDecoder : JpegXlDecodeObserver, IPartialFrameRenderer
{
    // The units (WorkBudget) of a frame after the first one: its sections and tables, those of an extra channel, and the
    // samples of the extra channels beyond the first ones
    private const int UnitsPerFrame = 8192;
    private const int UnitsPerVarDctFrame = 40_000;
    private const int UnitsPerExtraChannel = 1024;
    private const int UnitsPerExtraSample = 4;
    private const int FreeExtraChannels = 4;

    private readonly ImageDecodeRequest _request;
    private readonly ImageCodecContext _context;
    private JpegXlStructureParser? _structure;
    private DecodedFrameSink? _sink;
    private PooledBuffer? _row;
    private JpegXlFrameRenderer? _renderer;
    private IccPipeline? _inkConversion;
    private PooledBuffer? _inks;
    private uint _visibleFrameIndex;

    // Scaled decoding: whether the image may be decoded from the LF image of its frame (the sink is then created with the
    // first frame), and the format and the profile of the sink
    private bool _mayDecodeLfImage;
    private bool _hasDecodedFrame;
    private PixelFormat _defaultPixelFormat;
    private IccProfile? _profile;
    private uint _invisibleFrameIndex;
    private bool _stillFramePending;

    // The number of complete passes at each checkpoint of the frame that is being received
    private readonly List<int> _stages = [];

    // The number of passes of the last rendering of the frame that is being received, or -1
    private int _renderedPassCount = -1;

    // Layer mode (JpegXlLayeredImage): the layers decoded so far, and what each reference slot holds
    private readonly List<JpegXlDecodedLayer>? _layers;
    private readonly SlotContent[] _slots = new SlotContent[4];

    public JpegXlDecoder(ImageDecodeRequest request, ImageCodecContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        _request = request;
        _context = context;
    }

    /// <summary>
    /// Creates a decoder that gives the layers of a still image instead of the image they make: each regular frame is
    /// rendered at its own size, before it is blended (see <see cref="OnLayerFrame"/>).
    /// </summary>
    /// <param name="context">The per-input context.</param>
    /// <param name="layers">Receives the layers, from the bottom one up; the caller disposes their images.</param>
    public JpegXlDecoder(ImageCodecContext context, List<JpegXlDecodedLayer> layers)
        : this(ImageDecodeRequest.Create(new ImageDecodeOptions(), pixelFormat: null), context)
    {
        ArgumentNullException.ThrowIfNull(layers);
        _layers = layers;
    }

    /// <summary>What a reference slot holds for the layers of a still image.</summary>
    private enum SlotContent
    {
        /// <summary>Nothing: zeros.</summary>
        Empty,

        /// <summary>The layers decoded so far, blended.</summary>
        Layers,

        /// <summary>Anything else: fewer layers than were decoded, or a frame that is not a layer.</summary>
        Other,
    }

    public override void OnHeaderComplete(JpegXlStructureParser structure)
    {
        ArgumentNullException.ThrowIfNull(structure);
        _structure = structure;
        var profile = structure.Metadata.IccProfile;
        if (structure.Header.IsCmyk)
        {
            // Only a CMYK profile is adopted for a CMYK image. The rows are converted to the destination profile, which is
            // the one that labels the image
            var conversion = _request.CmykConversion ?? throw JpegXlFormat.Unsupported("The JPEG XL image has a black channel (CMYK): CMYK images are only loaded with a color conversion; set the CmykConversion property of the decode or reader options.", "CMYK");
            var transform = conversion.CreateTransform(profile) ?? throw JpegXlFormat.Unsupported("The JPEG XL image has a black channel (CMYK) and no CMYK color profile, and CmykConversionOptions.AssumedSourceProfile is null.", "CMYK without color profile");
            transform.Pipeline.EnsureWithinBudget(structure.Size.Area);
            _inkConversion?.ReleaseLookupTables();
            _inkConversion = transform.Pipeline.BindLookupTables(_context.Scope);
            profile = conversion.DestinationProfile;
        }

        _defaultPixelFormat = structure.DefaultPixelFormat;
        _profile = profile;
        if (_layers is not null)
        {
            if (structure.Header.HasAnimation)
                throw JpegXlFormat.Unsupported("The JPEG XL image is an animation: its frames are not the layers of a still image; load it with Image.Load.", "layers of an animation");

            // A layer is an image of straight alpha: the modes that do not weight by alpha give another result on its colors
            if (structure.Header.IsAlphaPremultiplied)
                throw JpegXlFormat.Unsupported("The JPEG XL image has premultiplied alpha: its layers are not read; load the image they make with Image.Load.", "layers with premultiplied alpha");

            return;
        }

        if (_request.IsScaled)
        {
            // Only a still image without extra channels may be decoded from the LF image of its frame, at 1/8 of its size:
            // the frame says whether it can be
            var header = structure.Header;
            var reduced = new Size(ImageDecodeRequest.GetScaledLength(structure.Size.Width, 8), ImageDecodeRequest.GetScaledLength(structure.Size.Height, 8));
            var mayBeReduced = _context.Sequential is null && !header.HasAnimation && header.ExtraChannels.Length == 0;
            if (_request.ScaleDenominator > 1 && (_request.ScaleDenominator != 8 || !mayBeReduced))
                throw _request.CreateUnsupportedScaleException(ImageFormat.JpegXl, !mayBeReduced ? GetFullResolutionReason(header) : "a JPEG XL image is only reduced to 1/8 of its size, from the LF image of its frame");

            _mayDecodeLfImage = mayBeReduced && (_request.ScaleDenominator == 8 || (_request.TargetSize is { } target && reduced.Width >= target.Width && reduced.Height >= target.Height));
            if (_mayDecodeLfImage)
                return;
        }

        CreateSink(structure.Size);
    }

    private string GetFullResolutionReason(JpegXlImageHeader header) => _context.Sequential is not null
        ? "a reader decodes JPEG XL images at full resolution"
        : header.HasAnimation ? "the frames of an animated JPEG XL image are not reduced" : "a JPEG XL image with extra channels (alpha, black...) is not reduced";

    private void CreateSink(Size size)
    {
        // The rows are written as RGBA for the gray formats with alpha and 16-bit RGB
        _sink = DecodedFrameSink.Create(_context, _request, ImageFormat.JpegXl, size, _defaultPixelFormat, PixelFormatWidening.GetWidenedFormat(_defaultPixelFormat), _profile);
        _sink.SetPartialFrameRenderer(this);
    }

    /// <summary>Gets a value indicating whether the LF image of a frame stands for the image at 1/8 of its size: see the remarks of the class.</summary>
    private static bool IsReducibleFrame(JpegXlImageHeader header, JpegXlFrameHeader frame, bool isDisplayed)
        => isDisplayed && frame.IsLast && frame.IsRegular && !frame.IsModular && frame.Upsampling == 1 && frame.ChromaSubsampling == default
            && (frame.Flags & (JpegXlFrameHeader.FlagNoise | JpegXlFrameHeader.FlagSplines | JpegXlFrameHeader.FlagUseLfFrame)) == 0
            && frame.Width == header.Width && frame.Height == header.Height && !JpegXlFrameRenderer.NeedsBlending(frame);

    public override bool OnFrame(JpegXlStructureParser structure, JpegXlFrameHeader frame, JpegXlToc toc, WebPPayloadBuffer sections)
    {
        ArgumentNullException.ThrowIfNull(structure);
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(toc);
        ArgumentNullException.ThrowIfNull(sections);
        var header = structure.Header;
        var isDisplayed = structure.IsDisplayed(frame);
        if (_layers is not null)
            return OnLayerFrame(structure, frame, toc, sections, isDisplayed);

        // The hidden frames that hold the patches of the image come first
        if (_mayDecodeLfImage && frame.Type != JpegXlFrameHeader.TypeReferenceOnly)
        {
            // The first other frame decides: the image is its LF image, or is decoded at full size
            _mayDecodeLfImage = false;
            if (IsReducibleFrame(header, frame, isDisplayed) && TryDecodeLfImage(structure, frame, toc, sections))
                return true;

            if (_request.ScaleDenominator > 1)
                throw _request.CreateUnsupportedScaleException(ImageFormat.JpegXl, "only a JPEG XL image of one VarDCT frame of 4:4:4 samples, without splines, noise, upsampling or patches that replace samples, is reduced");

            CreateSink(structure.Size);
        }

        // A hidden frame may precede the one that decides of the size of the image
        var sink = _sink;
        if (sink is null && !_mayDecodeLfImage)
            throw new InvalidOperationException("The JPEG XL header was not parsed.");

        _stages.Clear();
        _renderedPassCount = -1;
        if (isDisplayed)
        {
            _visibleFrameIndex++;
            _invisibleFrameIndex = 0;
            _context.Sequential?.SetFramePassCount(frame.PassCount);
        }
        else
        {
            _invisibleFrameIndex++;
        }

        var canBeReferenced = JpegXlFrameRenderer.CanBeReferenced(frame);
        if (!isDisplayed && !canBeReferenced && frame.Type != JpegXlFrameHeader.TypeLf)
        {
            // A frame that is neither shown nor referred to by a later frame changes nothing
            JpegXlFrameDecoder.EnsureSupported(frame);
            return true;
        }

        // The pixels of a frame that is decoded without being shown (a reference, an LF frame, a layer), and those a shown
        // frame has beyond the image, are not charged with a frame: a few bytes can describe many of them
        var framePixels = (long)frame.Width * frame.Height;
        var hiddenPixels = isDisplayed ? framePixels - ((long)header.Width * header.Height) : framePixels;
        if (hiddenPixels > 0)
        {
            _context.Tracker.ChargeHiddenPixels(hiddenPixels);
        }

        if (isDisplayed)
        {
            // Before the frame is decoded: its pixels count for the budget of the work of its transforms, trees and splines
            sink!.ChargeNextFrame();
        }

        ChargeFollowingFrame(header, frame);
        var duration = structure.GetDuration(frame);

        // The rows of a large frame that nothing else reads are written while its groups are decoded, from a part of its samples
        var rowOutput = isDisplayed && !canBeReferenced && _inkConversion is null && !header.IsAlphaPremultiplied && sink!.CanWriteRowsConcurrently
            && frame.Width == header.Width && frame.Height == header.Height && !JpegXlFrameRenderer.NeedsBlending(frame) && JpegXlFrameDecoder.CanWriteRows(header, frame)
            ? new RowOutput(this, structure, sink, frame, duration)
            : null;
        using (var decoded = JpegXlFrameDecoder.Decode(header, frame, toc, sections.Data, _renderer?.GetLfFrame(frame.LfLevel), _context.Configuration.EffectiveMaxDegreeOfParallelism, _context.Tracker.Work, _context.Scope, _context.CancellationToken, rowOutput))
        {
            if (rowOutput is not null)
            {
                // The frame is written
            }
            else if (isDisplayed && _inkConversion is null && !PixelFormats.IsFloatingPoint(sink!.SourcePixelFormat) && CanWriteSamplesAsStored(header, frame, decoded, canBeReferenced))
            {
                sink.BeginFrame(duration, isFullyWritten: true);
                WriteFrame(sink, header, decoded.Modular);
            }
            else
            {
                using var canvas = GetRenderer(structure).Render(decoded, frame, isDisplayed, _visibleFrameIndex, _invisibleFrameIndex, defersColorTransform: _inkConversion is null && !header.IsAlphaPremultiplied);
                if (canvas is null)
                    return true;

                sink!.BeginFrame(duration, isFullyWritten: true);
                WriteCanvas(sink, header, canvas, GetRenderer(structure).OutputColorChannelCount);
            }
        }

        if (header.HasAnimation)
            return sink!.EndImage();

        // The still image ends in OnEnd, after the metadata boxes that follow the codestream
        _stillFramePending = true;
        return true;
    }

    /// <summary>
    /// Charges what a frame costs whatever its size, for each frame after the first one: a file may have as many frames of
    /// one sample, hidden or not, as it has times some 30 bytes. The samples of the extra channels are counted here too,
    /// since the pixels that are charged to the limits do not depend on the number of channels.
    /// </summary>
    private void ChargeFollowingFrame(JpegXlImageHeader header, JpegXlFrameHeader frame)
    {
        if (!_hasDecodedFrame)
        {
            _hasDecodedFrame = true;
            return;
        }

        var extraChannelCount = header.ExtraChannels.Length;
        _context.Tracker.Work.Charge((frame.IsModular ? UnitsPerFrame : UnitsPerVarDctFrame) + ((long)extraChannelCount * UnitsPerExtraChannel) + ((long)frame.Width * frame.Height * Math.Max(0, extraChannelCount - FreeExtraChannels) * UnitsPerExtraSample));
    }

    /// <summary>
    /// Decodes a frame in layer mode. A regular frame is a layer: it is rendered as usual, and its samples after the color
    /// transform, before they are blended, are its image. A layer must be blended with the layers below it, and be saved for
    /// the next one: it draws on the slot that holds the layers decoded so far (or on an empty slot, below the first layer),
    /// with the same blending for its color and alpha channels, alpha weights from the alpha channel, and no clamping.
    /// Other frames (LF frames, sources of patches) are rendered for the frames that refer to them.
    /// </summary>
    private bool OnLayerFrame(JpegXlStructureParser structure, JpegXlFrameHeader frame, JpegXlToc toc, WebPPayloadBuffer sections, bool isDisplayed)
    {
        var header = structure.Header;
        var isLayer = frame.IsRegular && !(frame.SaveBeforeColorTransform && !frame.IsLast);
        if (isLayer)
        {
            ValidateLayer(header, frame);
        }

        if (isDisplayed)
        {
            _visibleFrameIndex++;
            _invisibleFrameIndex = 0;
        }
        else
        {
            _invisibleFrameIndex++;
        }

        // A layer is charged as a frame of its own size before it is decoded, and its image is created without charging it
        // again (CreateLayerImage); its name is read first, so that an invalid name leaves no image behind
        string? name = null;
        if (isLayer)
        {
            name = DecodeName(frame.Name);
            _context.Tracker.ChargeFrame(new Size(checked((int)frame.Width), checked((int)frame.Height)));
        }
        else
        {
            _context.Tracker.ChargeHiddenPixels((long)frame.Width * frame.Height);
        }

        ChargeFollowingFrame(header, frame);
        JpegXlImageBuffer? layer = null;
        try
        {
            using (var decoded = JpegXlFrameDecoder.Decode(header, frame, toc, sections.Data, _renderer?.GetLfFrame(frame.LfLevel), _context.Configuration.EffectiveMaxDegreeOfParallelism, _context.Tracker.Work, _context.Scope, _context.CancellationToken))
            {
                _renderer ??= new JpegXlFrameRenderer(header, structure.XybIccOutput, _context.Tracker.Work, _context.Scope, _context.CancellationToken, _context.Configuration.EffectiveMaxDegreeOfParallelism);
                using var canvas = _renderer.Render(decoded, frame, isDisplayed, _visibleFrameIndex, _invisibleFrameIndex, layerCapture: isLayer ? buffer => layer = buffer.Clone(_context.Scope) : null);
            }

            if (layer is not null)
            {
                var image = CreateLayerImage(structure, layer);
                try
                {
                    _layers!.Add(new JpegXlDecodedLayer(image, new Point(frame.X0, frame.Y0), (JpegXlBlendMode)frame.Blending.Mode, name));
                }
                catch
                {
                    image.Dispose();
                    throw;
                }
            }
        }
        finally
        {
            layer?.Dispose();
        }

        // What the frame leaves in the slot it is saved to
        if (JpegXlFrameRenderer.CanBeReferenced(frame))
        {
            if (isLayer)
            {
                for (var i = 0; i < _slots.Length; i++)
                {
                    if (_slots[i] == SlotContent.Layers)
                    {
                        _slots[i] = SlotContent.Other;
                    }
                }
            }

            _slots[frame.SaveAsReference] = isLayer ? SlotContent.Layers : SlotContent.Other;
        }

        return true;
    }

    /// <summary>Throws when a frame is not a layer that <see cref="JpegXlLayer"/> describes: see <see cref="OnLayerFrame"/>.</summary>
    private void ValidateLayer(JpegXlImageHeader header, JpegXlFrameHeader frame)
    {
        var blending = frame.Blending;
        var readsSource = blending.Mode != JpegXlBlendingInfo.ModeReplace || !frame.IsFullFrame;
        if (readsSource)
        {
            var content = _slots[blending.Source];
            if (content != SlotContent.Layers && !(content == SlotContent.Empty && _layers!.Count == 0))
                throw JpegXlFormat.Unsupported("A frame of the JPEG XL image is blended with a reference frame that is not the layers below it: the image cannot be described as a list of layers.", "layer blended with another reference frame");
        }

        var alphaIndex = header.AlphaChannelIndex;
        if (IsClamped(blending) || (UsesAlphaWeights(blending, header) && blending.AlphaChannel != alphaIndex))
            throw JpegXlFormat.Unsupported("A frame of the JPEG XL image clamps its blending, or weights it with an extra channel that is not its alpha channel: the image cannot be described as a list of layers.", "layer blending");

        if (alphaIndex >= 0)
        {
            var alpha = frame.ExtraChannelBlending[alphaIndex];
            if (alpha.Mode != blending.Mode || (readsSource && alpha.Source != blending.Source) || IsClamped(alpha) || (UsesAlphaWeights(alpha, header) && alpha.AlphaChannel != alphaIndex))
                throw JpegXlFormat.Unsupported("A frame of the JPEG XL image blends its alpha channel differently from its colors: the image cannot be described as a list of layers.", "layer blending of the alpha channel");
        }

        static bool UsesAlphaWeights(JpegXlBlendingInfo blending, JpegXlImageHeader header)
            => header.ExtraChannels.Length > 0 && blending.Mode is JpegXlBlendingInfo.ModeBlend or JpegXlBlendingInfo.ModeMulAdd;

        static bool IsClamped(JpegXlBlendingInfo blending) => blending.Clamp && blending.Mode is not (JpegXlBlendingInfo.ModeReplace or JpegXlBlendingInfo.ModeAdd);
    }

    /// <summary>Converts the samples of a layer, already charged as a frame (<see cref="OnLayerFrame"/>), to an image of the default pixel format of the file.</summary>
    private Image CreateLayerImage(JpegXlStructureParser structure, JpegXlImageBuffer layer)
    {
        using var sink = DecodedFrameSink.Create(_context, _request with { IsEmbeddedPayload = true }, ImageFormat.JpegXl, new Size(layer.Width, layer.Height), _defaultPixelFormat, PixelFormatWidening.GetWidenedFormat(_defaultPixelFormat), _profile);
        sink.BeginFrame(FrameDuration.Zero);
        WriteCanvas(sink, structure.Header, layer, _renderer!.OutputColorChannelCount);
        sink.EndImage();
        return sink.Build(structure.Metadata, animation: null);
    }

    private static string? DecodeName(byte[] name)
    {
        if (name.Length == 0)
            return null;

        try
        {
            return JpegXlLayer.StrictUtf8.GetString(name);
        }
        catch (DecoderFallbackException)
        {
            throw JpegXlFormat.Invalid("the name of a frame is not UTF-8 text.");
        }
    }

    /// <summary>Gets the row buffer of the pixel rows, at least of a length.</summary>
    private Span<byte> RentRow(int length)
    {
        if (_row is null || _row.RawBuffer.Length < length)
        {
            _row?.Dispose();
            _row = null;
            _row = _context.Scope.Rent(length, AllocationKind.DecoderState, clear: false);
        }

        return _row.RawBuffer.AsSpan(0, length);
    }

    /// <summary>Decodes a still image at 1/8 of its size from the LF image of the only frame that is shown.</summary>
    /// <returns><see langword="false"/> when the frame has patches whose means cannot be added to its LF image: nothing is written.</returns>
    private bool TryDecodeLfImage(JpegXlStructureParser structure, JpegXlFrameHeader frame, JpegXlToc toc, WebPPayloadBuffer sections)
    {
        var header = structure.Header;
        using (var decoded = JpegXlFrameDecoder.DecodeLfImage(header, frame, toc, sections.Data, _context.Tracker.Work, _context.Scope, _context.CancellationToken))
        {
            if (decoded.Patches is { IsAdditive: false })
                return false;

            CreateSink(new Size(ImageDecodeRequest.GetScaledLength(structure.Size.Width, 8), ImageDecodeRequest.GetScaledLength(structure.Size.Height, 8)));
            var sink = _sink!;
            _visibleFrameIndex++;
            _renderer ??= new JpegXlFrameRenderer(header, structure.XybIccOutput, _context.Tracker.Work, _context.Scope, _context.CancellationToken, _context.Configuration.EffectiveMaxDegreeOfParallelism);
            using var canvas = _renderer.RenderLfImage(decoded, frame);
            sink.BeginFrame(FrameDuration.Zero);
            WriteCanvas(sink, header, canvas, _renderer.OutputColorChannelCount);
        }

        // The still image ends in OnEnd, after the metadata boxes that follow the codestream
        _stillFramePending = true;
        return true;
    }

    /// <summary>
    /// The stages of a frame that can be shown before it is complete: once <c>LfGlobal</c>, the LF groups and <c>HfGlobal</c>
    /// are received (the image at one eighth of its resolution), then once every group of each pass but the last is.
    /// </summary>
    public override long[] GetPayloadCheckpoints(JpegXlStructureParser structure, JpegXlFrameHeader frame, JpegXlToc toc)
    {
        ArgumentNullException.ThrowIfNull(structure);
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(toc);
        _stages.Clear();
        if (frame.Type != JpegXlFrameHeader.TypeRegular || toc.Sizes.Length == 1)
            return [];

        var lfGroupCount = (int)frame.LfGroupCount;
        var groupCount = (int)frame.GroupCount;
        var checkpoints = new List<long>(frame.PassCount);
        long boundary = 0;
        for (var section = 0; section < 2 + lfGroupCount; section++)
        {
            boundary = Math.Max(boundary, toc.Offsets[section] + toc.Sizes[section]);
        }

        for (var stage = 0; stage < frame.PassCount; stage++)
        {
            // The table of contents may be permuted: a stage ends with the last of its sections
            if (stage > 0)
            {
                var first = 2 + lfGroupCount + ((stage - 1) * groupCount);
                for (var section = first; section < first + groupCount; section++)
                {
                    boundary = Math.Max(boundary, toc.Offsets[section] + toc.Sizes[section]);
                }
            }

            // A stage that brings nothing before the end of the frame, or after the previous stage, is not shown
            if (boundary >= toc.TotalLength)
                break;

            if (boundary == 0)
                continue;

            if (checkpoints.Count > 0 && checkpoints[^1] == boundary)
            {
                _stages.RemoveAt(_stages.Count - 1);
                checkpoints.RemoveAt(checkpoints.Count - 1);
            }

            _stages.Add(stage);
            checkpoints.Add(boundary);
        }

        return [.. checkpoints];
    }

    public override void OnFramePartial(JpegXlStructureParser structure, JpegXlFrameHeader frame, JpegXlToc toc, WebPPayloadBuffer sections, int checkpoint)
    {
        ArgumentNullException.ThrowIfNull(structure);
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(toc);
        ArgumentNullException.ThrowIfNull(sections);
        var sink = _sink ?? throw new InvalidOperationException("The JPEG XL header was not parsed.");
        if (!sink.WantsRefinement)
            return;

        // The passes that are complete: none at the first stage, which only has the LF image
        var passCount = _stages[checkpoint];

        // An intermediate rendering decodes the frame once more: its pixels count like the ones of a frame that is not shown
        _context.Tracker.ChargeHiddenPixels((long)frame.Width * frame.Height);
        using var decoded = JpegXlFrameDecoder.DecodePartial(structure.Header, frame, toc, sections.Data, passCount, _renderer?.GetLfFrame(frame.LfLevel), _context.Configuration.EffectiveMaxDegreeOfParallelism, _context.Tracker.Work, _context.Scope, _context.CancellationToken);
        if (decoded is null)
            return;

        var downsampling = passCount == 0 ? 8 : 1 << frame.GetModularShiftBracket(passCount - 1).MinShift;
        WriteRefinement(structure, frame, decoded, sink, downsampling, passCount);
        _renderedPassCount = passCount;
    }

    /// <summary>Writes what is decoded of a frame that is shown as an intermediate rendering.</summary>
    private void WriteRefinement(JpegXlStructureParser structure, JpegXlFrameHeader frame, JpegXlDecodedFrame decoded, DecodedFrameSink sink, int downsampling, int passCount)
    {
        var header = structure.Header;
        var duration = structure.GetDuration(frame);
        if (_inkConversion is null && !PixelFormats.IsFloatingPoint(sink.SourcePixelFormat) && CanWriteSamplesAsStored(header, frame, decoded, canBeReferenced: false))
        {
            sink.BeginRefinement(duration);
            WriteFrame(sink, header, decoded.Modular);
        }
        else
        {
            var renderer = GetRenderer(structure);
            using var canvas = renderer.Render(decoded, frame, isDisplayed: true, _visibleFrameIndex + 1, invisibleFrameIndex: 0, isIntermediate: true);
            if (canvas is null)
                return;

            sink.BeginRefinement(duration);
            WriteCanvas(sink, header, canvas, renderer.OutputColorChannelCount);
        }

        sink.EndRefinement(downsampling, passCount);
    }

    /// <summary>
    /// Shows what was received of the frame whose sections are missing: its complete sections
    /// (<see cref="JpegXlFrameDecoder.DecodeIncomplete"/>), or the LF frame that precedes it when its own LF image is not complete.
    /// </summary>
    public bool TryRenderPartialFrame()
    {
        if (_structure is not { } structure || _sink is not { } sink)
            return false;

        var header = structure.Header;
        structure.TryGetIncompleteFrame(out var frame, out var toc, out var sections);
        if (frame is not null && sections is { IsComplete: false } && (structure.IsDisplayed(frame) || frame.Type == JpegXlFrameHeader.TypeLf))
        {
            // An intermediate rendering decodes the frame once more: its pixels count like the ones of a frame that is not shown
            _context.Tracker.ChargeHiddenPixels((long)frame.Width * frame.Height);
            using var decoded = JpegXlFrameDecoder.DecodeIncomplete(header, frame, toc!, sections, _renderer?.GetLfFrame(frame.LfLevel), _renderedPassCount, _context.Configuration.EffectiveMaxDegreeOfParallelism, _context.Tracker.Work, _context.Scope, _context.CancellationToken, out var passCount);
            if (decoded is not null && frame.Type != JpegXlFrameHeader.TypeLf)
            {
                WriteRefinement(structure, frame, decoded, sink, passCount == 0 ? 8 : 1 << frame.GetModularShiftBracket(passCount - 1).MinShift, passCount);
                return true;
            }

            if (decoded is not null)
            {
                using var lfFrame = GetRenderer(structure).RenderIncompleteLfFrame(decoded, frame);
                return TryWriteLfFrame(structure, sink, lfFrame, frame.LfLevel, frame);
            }
        }

        if (_renderedPassCount >= 0)
            return false;

        // Nothing of the frame is shown yet, but an LF frame may be: the one of an earlier frame of an animation is not the image
        return frame is not null && !header.HasAnimation && _renderer?.GetMostDetailedLfFrame(out var level) is { } last && TryWriteLfFrame(structure, sink, last, level, frame);
    }

    /// <summary>Writes the image that an LF frame gives as an intermediate rendering.</summary>
    private bool TryWriteLfFrame(JpegXlStructureParser structure, DecodedFrameSink sink, JpegXlImageBuffer lfFrame, int level, JpegXlFrameHeader frame)
    {
        var header = structure.Header;
        if (header.HasAnimation || !header.IsXybEncoded)
            return false;

        _context.Tracker.ChargeHiddenPixels((long)header.Width * header.Height);
        var renderer = GetRenderer(structure);
        using var canvas = renderer.RenderLfFrame(lfFrame, level, frame);
        if (canvas is null)
            return false;

        sink.BeginRefinement(FrameDuration.Zero);
        WriteCanvas(sink, header, canvas, renderer.OutputColorChannelCount);
        sink.EndRefinement(1 << (3 * level), passCount: 0);
        return true;
    }

    private JpegXlFrameRenderer GetRenderer(JpegXlStructureParser structure)
        => _renderer ??= new JpegXlFrameRenderer(structure.Header, structure.XybIccOutput, _context.Tracker.Work, _context.Scope, _context.CancellationToken, _context.Configuration.EffectiveMaxDegreeOfParallelism);

    /// <summary>Gets a value indicating whether the samples of a frame are integer samples that are shown as they are stored: no floating-point value is involved.</summary>
    private static bool CanWriteSamplesAsStored(JpegXlImageHeader header, JpegXlFrameHeader frame, JpegXlDecodedFrame decoded, bool canBeReferenced)
    {
        var isUpsampled = frame.Upsampling != 1 || frame.ExtraChannelUpsampling.Any(factor => factor != 1);
        var isFiltered = frame.RestorationFilter.IsGaborEnabled || frame.RestorationFilter.EpfIterations != 0 || (frame.Flags & (JpegXlFrameHeader.FlagPatches | JpegXlFrameHeader.FlagNoise | JpegXlFrameHeader.FlagSplines)) != 0;
        return !canBeReferenced && !decoded.HasPlanes && !isUpsampled && !isFiltered && !header.IsXybEncoded && !header.IsAlphaPremultiplied && !frame.IsYCbCr && !JpegXlFrameRenderer.NeedsBlending(frame);
    }

    public override void OnEnd(JpegXlStructureParser structure)
    {
        ArgumentNullException.ThrowIfNull(structure);
        if (_stillFramePending)
        {
            _stillFramePending = false;
            var sink = _sink!;
            sink.UpdateMetadata(structure.Metadata);
            sink.EndImage();
        }
    }

    public override Image GetResult()
    {
        if (_layers is not null)
            throw new InvalidOperationException("A decoder of layers gives no image.");

        var structure = _structure ?? throw new InvalidOperationException("The JPEG XL file was not decoded.");
        return _sink!.Build(structure.Metadata, structure.Animation);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _row?.Dispose();
            _inkConversion?.ReleaseLookupTables();
            _row = null;
            _inks?.Dispose();
            _inks = null;
            _renderer?.Dispose();
            _renderer = null;
            _sink?.Dispose();
            _sink = null;
        }

        base.Dispose(disposing);
    }

    private static void WriteFrame(DecodedFrameSink sink, JpegXlImageHeader header, JpegXlModularImage channels)
    {
        var format = sink.SourcePixelFormat;
        var width = (int)header.Width;

        var colorCount = header.ColorChannelCount;
        var alphaIndex = header.AlphaChannelIndex;
        var alpha = alphaIndex >= 0 ? channels.Channels[colorCount + alphaIndex] : null;
        var colorMax = (1 << header.BitDepth.BitsPerSample) - 1;
        var alphaMax = alphaIndex >= 0 ? (1 << header.ExtraChannels[alphaIndex].BitDepth.BitsPerSample) - 1 : 0;
        var is16Bit = PixelFormats.GetBitsPerComponent(format) == 16;
        var targetMax = is16Bit ? ushort.MaxValue : byte.MaxValue;
        var first = channels.Channels[0];
        var second = colorCount == 3 ? channels.Channels[1] : first;
        var third = colorCount == 3 ? channels.Channels[2] : first;

        sink.WriteRows((y, row) =>
        {
            var a = first.GetRow(y);
            var b = second.GetRow(y);
            var c = third.GetRow(y);
            var alphaRow = alpha is null ? default : alpha.GetRow(y);
            switch (format)
            {
                case PixelFormat.Gray8:
                    for (var x = 0; x < width; x++)
                    {
                        row[x] = (byte)Scale(a[x], colorMax, targetMax);
                    }

                    break;

                case PixelFormat.Gray16:
                {
                    var samples = unsafe(MemoryMarshal.Cast<byte, ushort>(row));
                    for (var x = 0; x < width; x++)
                    {
                        samples[x] = (ushort)Scale(a[x], colorMax, targetMax);
                    }

                    break;
                }

                case PixelFormat.Rgb24:
                    WriteRgb24Row(a, b, c, colorMax, row);
                    break;

                case PixelFormat.Rgba32:
                    WriteRgba32Row(a, b, c, alphaRow, colorMax, alpha is null ? 0 : alphaMax, row);
                    break;

                default:
                {
                    var samples = unsafe(MemoryMarshal.Cast<byte, ushort>(row));
                    for (var x = 0; x < width; x++)
                    {
                        samples[x * 4] = (ushort)Scale(a[x], colorMax, targetMax);
                        samples[(x * 4) + 1] = (ushort)Scale(b[x], colorMax, targetMax);
                        samples[(x * 4) + 2] = (ushort)Scale(c[x], colorMax, targetMax);
                        samples[(x * 4) + 3] = alpha is null ? ushort.MaxValue : (ushort)Scale(alphaRow[x], alphaMax, targetMax);
                    }

                    break;
                }
            }
        });
    }

    /// <summary>
    /// Writes a row of Rgb24 pixels from three channels whose largest value is <paramref name="max"/>. Samples of 8 bits are
    /// clamped and packed four pixels at a time; the bytes are those of <see cref="WriteRgb24RowScalar"/>.
    /// </summary>
    internal static void WriteRgb24Row(ReadOnlySpan<int> red, ReadOnlySpan<int> green, ReadOnlySpan<int> blue, int max, Span<byte> row)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated && max == byte.MaxValue)
        {
            // Each pixel packed in an integer, then the fourth byte of each removed: the 16 bytes stored overlap the next pixels,
            // which the next iteration writes
            var indices = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 15, 15, 15, 15);
            for (; x <= red.Length - 4 && (x * 3) + 16 <= row.Length; x += 4)
            {
                var pixels = Pack(red.Slice(x, 4), green.Slice(x, 4), blue.Slice(x, 4), Vector128<int>.Zero);
                Vector128.Shuffle(pixels.AsByte(), indices).CopyTo(row.Slice(x * 3, 16));
            }
        }

        WriteRgb24RowScalar(red, green, blue, max, row, x);
    }

    /// <summary>The scalar reference of <see cref="WriteRgb24Row"/>, from the pixel <paramref name="start"/> on.</summary>
    internal static void WriteRgb24RowScalar(ReadOnlySpan<int> red, ReadOnlySpan<int> green, ReadOnlySpan<int> blue, int max, Span<byte> row, int start = 0)
    {
        for (var x = start; x < red.Length; x++)
        {
            row[x * 3] = (byte)Scale(red[x], max, byte.MaxValue);
            row[(x * 3) + 1] = (byte)Scale(green[x], max, byte.MaxValue);
            row[(x * 3) + 2] = (byte)Scale(blue[x], max, byte.MaxValue);
        }
    }

    /// <summary>
    /// Writes a row of Rgba32 pixels from three channels whose largest value is <paramref name="max"/> and an alpha channel
    /// whose largest value is <paramref name="alphaMax"/>, or opaque pixels when <paramref name="alphaMax"/> is 0. Samples of
    /// 8 bits are clamped and packed four pixels at a time; the bytes are those of <see cref="WriteRgba32RowScalar"/>.
    /// </summary>
    internal static void WriteRgba32Row(ReadOnlySpan<int> red, ReadOnlySpan<int> green, ReadOnlySpan<int> blue, ReadOnlySpan<int> alpha, int max, int alphaMax, Span<byte> row)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated && max == byte.MaxValue && alphaMax is 0 or byte.MaxValue)
        {
            var opaque = Vector128.Create(byte.MaxValue << 24);
            for (; x <= red.Length - 4; x += 4)
            {
                var pixels = alphaMax == 0
                    ? Pack(red.Slice(x, 4), green.Slice(x, 4), blue.Slice(x, 4), opaque)
                    : Pack(red.Slice(x, 4), green.Slice(x, 4), blue.Slice(x, 4), Clamp(Vector128.Create(alpha.Slice(x, 4))) << 24);
                pixels.AsByte().CopyTo(row.Slice(x * 4, 16));
            }
        }

        WriteRgba32RowScalar(red, green, blue, alpha, max, alphaMax, row, x);
    }

    /// <summary>The scalar reference of <see cref="WriteRgba32Row"/>, from the pixel <paramref name="start"/> on.</summary>
    internal static void WriteRgba32RowScalar(ReadOnlySpan<int> red, ReadOnlySpan<int> green, ReadOnlySpan<int> blue, ReadOnlySpan<int> alpha, int max, int alphaMax, Span<byte> row, int start = 0)
    {
        for (var x = start; x < red.Length; x++)
        {
            row[x * 4] = (byte)Scale(red[x], max, byte.MaxValue);
            row[(x * 4) + 1] = (byte)Scale(green[x], max, byte.MaxValue);
            row[(x * 4) + 2] = (byte)Scale(blue[x], max, byte.MaxValue);
            row[(x * 4) + 3] = alphaMax == 0 ? byte.MaxValue : (byte)Scale(alpha[x], alphaMax, byte.MaxValue);
        }
    }

    /// <summary>Packs four pixels of 8-bit samples, little-endian, red in the lowest byte; <paramref name="high"/> holds the fourth byte.</summary>
    private static Vector128<int> Pack(ReadOnlySpan<int> red, ReadOnlySpan<int> green, ReadOnlySpan<int> blue, Vector128<int> high)
        => Clamp(Vector128.Create(red)) | (Clamp(Vector128.Create(green)) << 8) | (Clamp(Vector128.Create(blue)) << 16) | high;

    /// <summary>Clamps four samples to the range of a byte, as <see cref="Scale"/> does when the sample has 8 bits.</summary>
    private static Vector128<int> Clamp(Vector128<int> value) => Vector128.Min(Vector128.Max(value, Vector128<int>.Zero), Vector128.Create((int)byte.MaxValue));

    /// <summary>
    /// Writes an image of floating-point samples: they are rounded to the depth of the pixel format, kept as they are by a
    /// floating-point pixel format, or converted from inks to colors.
    /// </summary>
    private void WriteCanvas(DecodedFrameSink sink, JpegXlImageHeader header, JpegXlImageBuffer canvas, int colorChannelCount)
    {
        if (_inkConversion is { } inkConversion)
        {
            WriteInkCanvas(sink, header, canvas, inkConversion);
            return;
        }

        var format = sink.SourcePixelFormat;
        if (header.IsAlphaPremultiplied)
        {
            Unpremultiply(header, canvas, colorChannelCount, PixelFormats.IsFloatingPoint(format));
        }

        var alphaIndex = header.AlphaChannelIndex;
        var alphaChannel = alphaIndex >= 0 ? canvas.ColorChannelCount + alphaIndex : -1;
        sink.WriteRows((y, row) =>
        {
            canvas.PendingRowTransform?.Invoke(y);

            // A grayscale image has a single color channel: it is replicated when the pixel format has three
            var first = canvas.GetRow(0, y);
            var second = colorChannelCount == 3 ? canvas.GetRow(1, y) : first;
            var third = colorChannelCount == 3 ? canvas.GetRow(2, y) : first;
            var alphaRow = alphaChannel >= 0 ? canvas.GetRow(alphaChannel, y) : default;
            WriteSamples(format, first, second, third, alphaRow, row);
        });
    }

    /// <summary>Writes a row of samples in any pixel format that the rows of an XYB or blended image are written in; without an alpha row, it is opaque.</summary>
    private static void WriteSamples(PixelFormat format, ReadOnlySpan<float> first, ReadOnlySpan<float> second, ReadOnlySpan<float> third, ReadOnlySpan<float> alphaRow, Span<byte> row)
    {
        if (PixelFormats.IsFloatingPoint(format))
        {
            WriteFloatingPointSamples(format, first, second, third, alphaRow, row);
            return;
        }

        var width = first.Length;
        var isGrayFormat = PixelFormats.IsGrayscale(format);
        if (PixelFormats.GetBitsPerComponent(format) == 16)
        {
            var samples = unsafe(MemoryMarshal.Cast<byte, ushort>(row));
            if (isGrayFormat)
            {
                for (var x = 0; x < width; x++)
                {
                    samples[x] = (ushort)ToInteger(first[x], ushort.MaxValue);
                }
            }
            else
            {
                for (var x = 0; x < width; x++)
                {
                    samples[x * 4] = (ushort)ToInteger(first[x], ushort.MaxValue);
                    samples[(x * 4) + 1] = (ushort)ToInteger(second[x], ushort.MaxValue);
                    samples[(x * 4) + 2] = (ushort)ToInteger(third[x], ushort.MaxValue);
                    samples[(x * 4) + 3] = alphaRow.IsEmpty ? ushort.MaxValue : (ushort)ToInteger(alphaRow[x], ushort.MaxValue);
                }
            }
        }
        else if (isGrayFormat)
        {
            for (var x = 0; x < width; x++)
            {
                row[x] = (byte)ToInteger(first[x], byte.MaxValue);
            }
        }
        else
        {
            WriteCanvasRow(first, second, third, alphaRow, PixelFormats.HasAlpha(format), !alphaRow.IsEmpty, row);
        }
    }

    /// <summary>
    /// Divides the colors of an image, in place, by the alpha of their pixel. A pixel whose alpha is 0 keeps the colors of
    /// floating-point samples, which are the light it emits, as OpenEXR images do; integer samples, which cannot hold them, are
    /// transparent black.
    /// </summary>
    private void Unpremultiply(JpegXlImageHeader header, JpegXlImageBuffer canvas, int colorChannelCount, bool isFloatingPoint)
    {
        for (var y = 0; y < canvas.Height; y++)
        {
            if ((y & 63) == 0)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
            }

            var alpha = canvas.GetRow(canvas.ColorChannelCount + header.AlphaChannelIndex, y);
            for (var c = 0; c < colorChannelCount; c++)
            {
                var row = canvas.GetRow(c, y);
                for (var x = 0; x < row.Length; x++)
                {
                    if (isFloatingPoint ? alpha[x] != 0 : alpha[x] > 0)
                    {
                        row[x] /= alpha[x];
                    }
                    else if (!isFloatingPoint)
                    {
                        row[x] = 0;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Writes a row to a floating-point pixel format: the samples are kept as they are, values outside [0, 1] included
    /// (half-precision pixels round them to the nearest half-precision number), and a row without alpha is opaque.
    /// </summary>
    private static void WriteFloatingPointSamples(PixelFormat format, ReadOnlySpan<float> first, ReadOnlySpan<float> second, ReadOnlySpan<float> third, ReadOnlySpan<float> alphaRow, Span<byte> row)
    {
        var width = first.Length;
        if (format == PixelFormat.RgbaHalf)
        {
            var samples = unsafe(MemoryMarshal.Cast<byte, Half>(row));
            for (var x = 0; x < width; x++)
            {
                samples[x * 4] = (Half)first[x];
                samples[(x * 4) + 1] = (Half)second[x];
                samples[(x * 4) + 2] = (Half)third[x];
                samples[(x * 4) + 3] = alphaRow.IsEmpty ? Half.One : (Half)alphaRow[x];
            }
        }
        else
        {
            var samples = unsafe(MemoryMarshal.Cast<byte, float>(row));
            for (var x = 0; x < width; x++)
            {
                samples[x * 4] = first[x];
                samples[(x * 4) + 1] = second[x];
                samples[(x * 4) + 2] = third[x];
                samples[(x * 4) + 3] = alphaRow.IsEmpty ? 1f : alphaRow[x];
            }
        }
    }

    /// <summary>
    /// Writes an image of inks: cyan, magenta and yellow in the color channels and black in its extra channel, where 1 is no
    /// ink (ISO/IEC 18181-1, the black extra channel). Each ink is rounded to the depth of the pixel format (8 or 16 bits),
    /// complemented to the ICC convention (0 is no ink), and the four inks are converted to the colors of the destination
    /// profile; the alpha channel is copied.
    /// </summary>
    private void WriteInkCanvas(DecodedFrameSink sink, JpegXlImageHeader header, JpegXlImageBuffer canvas, IccPipeline conversion)
    {
        var format = sink.SourcePixelFormat;
        var width = canvas.Width;
        var height = canvas.Height;
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        var row = RentRow(checked(width * bytesPerPixel));
        var is16Bit = PixelFormats.GetBitsPerComponent(format) == 16;
        var max = is16Bit ? ushort.MaxValue : byte.MaxValue;
        var alphaIndex = header.AlphaChannelIndex;
        var alphaChannel = alphaIndex >= 0 ? canvas.ColorChannelCount + alphaIndex : -1;
        var blackChannel = canvas.ColorChannelCount + header.BlackChannelIndex;

        // Four inks then, for 16-bit samples and for images with alpha, the opacity that the conversion copies
        var hasOpacity = is16Bit || PixelFormats.HasAlpha(format);
        var stride = hasOpacity ? 5 : 4;
        var length = checked(width * stride * (is16Bit ? sizeof(ushort) : 1));
        _inks ??= _context.Scope.Rent(length, AllocationKind.DecoderState, clear: false);
        var inkBytes = _inks.RawBuffer.AsSpan(0, length);

        using var target = sink.LeaseCurrentFrame();
        for (var y = 0; y < height; y++)
        {
            if ((y & 63) == 0)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
            }

            var cyan = canvas.GetRow(0, y);
            var magenta = canvas.GetRow(1, y);
            var yellow = canvas.GetRow(2, y);
            var black = canvas.GetRow(blackChannel, y);
            var alphaRow = alphaChannel >= 0 ? canvas.GetRow(alphaChannel, y) : default;
            if (is16Bit)
            {
                var inks = unsafe(MemoryMarshal.Cast<byte, ushort>(inkBytes));
                for (var x = 0; x < width; x++)
                {
                    var offset = x * 5;
                    inks[offset] = (ushort)(max - ToInteger(cyan[x], max));
                    inks[offset + 1] = (ushort)(max - ToInteger(magenta[x], max));
                    inks[offset + 2] = (ushort)(max - ToInteger(yellow[x], max));
                    inks[offset + 3] = (ushort)(max - ToInteger(black[x], max));
                    inks[offset + 4] = alphaChannel < 0 ? ushort.MaxValue : (ushort)ToInteger(alphaRow[x], max);
                }

                ColorConversionKernels.Convert<ushort, IccUInt16Sample>(conversion, inks, unsafe(MemoryMarshal.Cast<byte, ushort>(row)), 5, 4);
            }
            else
            {
                for (var x = 0; x < width; x++)
                {
                    var offset = x * stride;
                    inkBytes[offset] = (byte)(max - ToInteger(cyan[x], max));
                    inkBytes[offset + 1] = (byte)(max - ToInteger(magenta[x], max));
                    inkBytes[offset + 2] = (byte)(max - ToInteger(yellow[x], max));
                    inkBytes[offset + 3] = (byte)(max - ToInteger(black[x], max));
                    if (hasOpacity)
                    {
                        inkBytes[offset + 4] = alphaChannel < 0 ? byte.MaxValue : (byte)ToInteger(alphaRow[x], max);
                    }
                }

                ColorConversionKernels.Convert<byte, IccByteSample>(conversion, inkBytes, row, stride, stride - 1);
            }

            sink.WriteRow(target, y, row);
        }
    }

    /// <summary>
    /// Writes a row of Rgb24 or Rgba32 pixels from floating-point samples (opaque when the image has no alpha channel),
    /// four or eight pixels at a time: each lane rounds and clamps as <see cref="ToInteger"/> does, and the bytes are those of
    /// <see cref="WriteCanvasRowScalar"/>.
    /// </summary>
    internal static void WriteCanvasRow(ReadOnlySpan<float> first, ReadOnlySpan<float> second, ReadOnlySpan<float> third, ReadOnlySpan<float> alpha, bool hasAlphaFormat, bool hasAlpha, Span<byte> row)
    {
        // The loads and the stores below are not checked again: the rows have the same length, and the conditions of the loops
        // keep the stores in the output
        if (second.Length < first.Length || third.Length < first.Length || (hasAlphaFormat && hasAlpha && alpha.Length < first.Length))
            throw new ArgumentOutOfRangeException(nameof(first));

        ref var firstStart = ref unsafe(MemoryMarshal.GetReference(first));
        ref var secondStart = ref unsafe(MemoryMarshal.GetReference(second));
        ref var thirdStart = ref unsafe(MemoryMarshal.GetReference(third));
        ref var alphaStart = ref unsafe(MemoryMarshal.GetReference(alpha));
        ref var target = ref unsafe(MemoryMarshal.GetReference(row));
        var x = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            // Eight pixels at a time; three-byte pixels are written as two halves of four, the second one over the unused
            // bytes of the first
            var opaque = Vector256.Create(byte.MaxValue << 24);
            var indices = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 15, 15, 15, 15);
            var pixelSize = hasAlphaFormat ? 4 : 3;
            for (; x <= first.Length - 8 && (x * pixelSize) + 32 <= row.Length; x += 8)
            {
                var high = hasAlphaFormat && hasAlpha ? ToByte256(unsafe(Vector256.LoadUnsafe(ref alphaStart, (nuint)x))) << 24 : opaque;
                var pixels = ToByte256(unsafe(Vector256.LoadUnsafe(ref firstStart, (nuint)x))) | (ToByte256(unsafe(Vector256.LoadUnsafe(ref secondStart, (nuint)x))) << 8) | (ToByte256(unsafe(Vector256.LoadUnsafe(ref thirdStart, (nuint)x))) << 16) | high;
                if (hasAlphaFormat)
                {
                    unsafe
                    {
                        pixels.AsByte().StoreUnsafe(ref target, (nuint)(x * 4));
                    }
                }
                else
                {
                    unsafe
                    {
                        Vector128.Shuffle(pixels.GetLower().AsByte(), indices).StoreUnsafe(ref target, (nuint)(x * 3));
                        Vector128.Shuffle(pixels.GetUpper().AsByte(), indices).StoreUnsafe(ref target, (nuint)((x * 3) + 12));
                    }
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            var opaque = Vector128.Create(byte.MaxValue << 24);
            var indices = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 15, 15, 15, 15);
            var pixelSize = hasAlphaFormat ? 4 : 3;
            for (; x <= first.Length - 4 && (x * pixelSize) + 16 <= row.Length; x += 4)
            {
                var high = hasAlphaFormat && hasAlpha ? ToByte(unsafe(Vector128.LoadUnsafe(ref alphaStart, (nuint)x))) << 24 : opaque;
                var pixels = ToByte(unsafe(Vector128.LoadUnsafe(ref firstStart, (nuint)x))) | (ToByte(unsafe(Vector128.LoadUnsafe(ref secondStart, (nuint)x))) << 8) | (ToByte(unsafe(Vector128.LoadUnsafe(ref thirdStart, (nuint)x))) << 16) | high;
                var bytes = hasAlphaFormat ? pixels.AsByte() : Vector128.Shuffle(pixels.AsByte(), indices);
                unsafe
                {
                    bytes.StoreUnsafe(ref target, (nuint)(x * pixelSize));
                }
            }
        }

        WriteCanvasRowScalar(first, second, third, alpha, hasAlphaFormat, hasAlpha, row, x);

        // ToInteger for 8-bit samples
        static Vector128<int> ToByte(Vector128<float> value)
        {
            var max = Vector128.Create((float)byte.MaxValue);
            var scaled = (value * max) + Vector128.Create(0.5f);
            var result = Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(scaled, max).AsInt32(), Vector128.Create((int)byte.MaxValue), Vector128.ConvertToInt32(scaled));
            return Vector128.ConditionalSelect(Vector128.GreaterThan(scaled, Vector128<float>.Zero).AsInt32(), result, Vector128<int>.Zero);
        }

        static Vector256<int> ToByte256(Vector256<float> value)
        {
            var max = Vector256.Create((float)byte.MaxValue);
            var scaled = (value * max) + Vector256.Create(0.5f);
            var result = Vector256.ConditionalSelect(Vector256.GreaterThanOrEqual(scaled, max).AsInt32(), Vector256.Create((int)byte.MaxValue), Vector256.ConvertToInt32(scaled));
            return Vector256.ConditionalSelect(Vector256.GreaterThan(scaled, Vector256<float>.Zero).AsInt32(), result, Vector256<int>.Zero);
        }
    }

    /// <summary>The scalar reference of <see cref="WriteCanvasRow"/>, from the pixel <paramref name="start"/> on.</summary>
    internal static void WriteCanvasRowScalar(ReadOnlySpan<float> first, ReadOnlySpan<float> second, ReadOnlySpan<float> third, ReadOnlySpan<float> alpha, bool hasAlphaFormat, bool hasAlpha, Span<byte> row, int start = 0)
    {
        var channels = hasAlphaFormat ? 4 : 3;
        for (var x = start; x < first.Length; x++)
        {
            row[x * channels] = (byte)ToInteger(first[x], byte.MaxValue);
            row[(x * channels) + 1] = (byte)ToInteger(second[x], byte.MaxValue);
            row[(x * channels) + 2] = (byte)ToInteger(third[x], byte.MaxValue);
            if (hasAlphaFormat)
            {
                row[(x * 4) + 3] = hasAlpha ? (byte)ToInteger(alpha[x], byte.MaxValue) : byte.MaxValue;
            }
        }
    }

    /// <summary>
    /// Rounds a sample, where 1 is the largest value, to the nearest integer of a depth; a sample outside the range is
    /// clamped. A 16-bit sample is rounded from the product in double precision: in single precision, <c>value * 65535</c>
    /// keeps 1/512 of a unit, which rounds a blended sample just below a half up, where djxl and jxl-oxide round it down. An
    /// 8-bit sample keeps the single-precision product of the vector path of <see cref="WriteCanvasRow"/>.
    /// </summary>
    private static int ToInteger(float value, int max)
    {
        if (max > byte.MaxValue)
        {
            var product = ((double)value * max) + 0.5;
            if (!(product > 0))
                return 0;

            return product >= max ? max : (int)product;
        }

        var scaled = (value * max) + 0.5f;
        if (!(scaled > 0))
            return 0;

        return scaled >= max ? max : (int)scaled;
    }

    /// <summary>Scales a sample of a depth to another one exactly, to the nearest value; a sample outside its range is clamped.</summary>
    private static int Scale(int value, int max, int targetMax)
    {
        value = Math.Clamp(value, 0, max);
        return max == targetMax ? value : (int)((((long)value * targetMax) + (max / 2)) / max);
    }

    /// <summary>Writes the rows of a frame without extra channels to the sink while its groups are decoded.</summary>
    private sealed class RowOutput(JpegXlDecoder decoder, JpegXlStructureParser structure, DecodedFrameSink sink, JpegXlFrameHeader frame, FrameDuration duration) : IJpegXlRowOutput
    {
        private readonly PixelFormat _format = sink.SourcePixelFormat;
        private JpegXlFrameRenderer? _frameRenderer;
        private PixelStorage? _storage;
        private bool _isGray;
        private JpegXlPatchDictionary.RowPatches? _patches;

        public int ScratchLength { get; } = sink.Plan.IsIdentity ? 0 : checked(sink.Canvas.Width * PixelFormats.GetBytesPerPixel(sink.SourcePixelFormat));

        public void Write(JpegXlPatchDictionary? patches, Action decodeRows)
        {
            _frameRenderer = decoder.GetRenderer(structure);
            using var patchRows = patches is null ? null : _frameRenderer.CreatePatchRows(patches, frame);
            _patches = patchRows;
            _isGray = _frameRenderer.OutputColorChannelCount == 1;
            sink.BeginFrame(duration, isFullyWritten: true);
            using var target = sink.LeaseCurrentFrame();
            _storage = target.Storage;
            decodeRows();
        }

        public void WriteRow(int y, Span<float> first, Span<float> second, Span<float> third, Span<byte> scratch)
        {
            _patches?.Apply(y, first, second, third);
            _frameRenderer!.ConvertRow(frame, first, second, third);

            // The gray samples are replicated when the pixel format has three color channels
            var green = _isGray ? first : second;
            var blue = _isGray ? first : third;
            if (sink.Plan.IsIdentity)
            {
                WriteSamples(_format, first, green, blue, alphaRow: default, _storage!.GetRowSpanCore(y));
                return;
            }

            WriteSamples(_format, first, green, blue, alphaRow: default, scratch);
            sink.WriteRow(_storage!, y, scratch);
        }
    }
}
