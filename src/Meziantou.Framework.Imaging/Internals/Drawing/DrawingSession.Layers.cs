using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Drawing;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>Layers: drawings made on a transparent image of their own, which is then drawn on the canvas as a whole.</content>
/// <remarks>
/// <para>
/// <b>Contract.</b> A layer is an image of the size of the canvas, with colors and alpha: <see cref="Rgba32"/> for the
/// 8-bit color formats, whose paint colors it holds exactly, and <see cref="Rgba64"/> for the others (a gray level
/// comes from 16-bit colors, so an 8-bit layer would not give a grayscale frame the gray a paint has on it). It is
/// transparent black when it starts. While it lasts, every draw call paints it instead of the canvas, with the rules of any frame of that
/// pixel format. When it ends, it is drawn on what was drawn on before it started (the frames, or the layer under
/// it) as an image is drawn at a whole position: its pixels converted to the pixel format like brush colors, combined
/// with the blend mode and the operator of the layer, the opacity of the layer multiplying the coverage as a clip does.
/// With the group opacity (<see cref="LayerOpacity.Group"/>) of an operator other than source-over, the opacity
/// multiplies the alpha of the converted pixels instead, as the opacity of a brush does (<see cref="LayerLevel.AlphaFactor"/>).
/// </para>
/// <para>
/// The clip that is active when a layer starts applies to the layer as a whole, when it is drawn; only its bounds are
/// used while the layer lasts, to leave out what could not be seen. The clips started inside a layer end inside it.
/// </para>
/// <para>
/// The image of a layer is created when a layer first starts at its depth, from the allocation scope of the image that
/// is drawn on, and kept until the session ends: a layer that starts again at that depth allocates nothing.
/// </para>
/// <para>
/// <b>Masks.</b> A mask is a layer drawn with <see cref="CompositeMode.DestinationIn"/> on the layer of what it masks:
/// what is under it is kept in proportion to its alpha. A luminance mask first replaces the alpha <c>a</c> of each of
/// its pixels by <c>round(a Y / M)</c> (to nearest, ties upward), where <c>Y</c> is the Rec. 709 luma of the pixel
/// (<see cref="PixelConverter.Luma"/>, on the stored samples) and <c>M</c> the largest sample value: white keeps,
/// black removes.
/// </para>
/// </remarks>
internal sealed partial class DrawingSession
{
    private readonly List<LayerLevel> _layers = [];
    private int _layerDepth;

    // The pixels of the frames that the draw calls may have changed (outside any layer), when they are tracked
    private bool _tracksDrawn;
    private int _drawnLeft;
    private int _drawnTop;
    private int _drawnRight;
    private int _drawnBottom;

    /// <summary>Starts a layer: the draw calls that follow paint it, until <see cref="PopLayer"/>.</summary>
    /// <param name="opacity">The opacity the layer is drawn with, from 0 to 1.</param>
    /// <param name="mode">The operator that combines the layer with what is under it.</param>
    /// <param name="blend">The blend mode that mixes the colors of the layer with those of what is under it.</param>
    /// <exception cref="ArgumentOutOfRangeException">The opacity is not between 0 and 1, or the operator or the blend mode is not defined.</exception>
    /// <exception cref="ImageResourceLimitException">The image of the layer exceeds the allocation limit.</exception>
    public void PushLayer(double opacity, CompositeMode mode, BlendMode blend) => PushLayer(opacity, mode, blend, LayerOpacity.Coverage);

    /// <summary>Starts a layer: the draw calls that follow paint it, until <see cref="PopLayer"/>.</summary>
    /// <param name="opacity">The opacity the layer is drawn with, from 0 to 1.</param>
    /// <param name="mode">The operator that combines the layer with what is under it.</param>
    /// <param name="blend">The blend mode that mixes the colors of the layer with those of what is under it.</param>
    /// <param name="opacityMode">How the opacity combines with the operator.</param>
    /// <exception cref="ArgumentOutOfRangeException">The opacity is not between 0 and 1, or the operator, the blend mode or the opacity mode is not defined.</exception>
    /// <exception cref="ImageResourceLimitException">The image of the layer exceeds the allocation limit.</exception>
    public void PushLayer(double opacity, CompositeMode mode, BlendMode blend, LayerOpacity opacityMode)
    {
        var coverage = ImageEvaluator.GetOpacityCoverage(opacity, nameof(opacity));
        if ((uint)mode > (uint)CompositeMode.Plus)
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "The composite mode is not valid.");

        if ((uint)blend > (uint)BlendMode.Luminosity)
            throw new ArgumentOutOfRangeException(nameof(blend), blend, "The blend mode is not valid.");

        ValidateLayerOpacity(opacityMode, nameof(opacityMode));
        var level = PushLayerCore(margin: 0);
        SetOpacity(level, opacity, coverage, mode, opacityMode);
        level.Mode = mode;
        level.Blend = blend;
        level.Effect = LayerEffect.None;
        level.IsLuminanceMask = false;
    }

    /// <summary>Validates how the opacity of a layer combines with its operator.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The mode is not defined.</exception>
    public static void ValidateLayerOpacity(LayerOpacity mode, string paramName)
    {
        if (mode is not (LayerOpacity.Coverage or LayerOpacity.Group))
            throw new ArgumentOutOfRangeException(paramName, mode, "The layer opacity mode is not valid.");
    }

    /// <summary>
    /// Sets the opacity a layer is drawn with: a coverage, or, for the group opacity of an operator other than
    /// source-over, a factor of the alpha of its pixels, as the opacity of a brush is. With source-over, both are the
    /// same: the coverage keeps the pixels of the layers that use it.
    /// </summary>
    private static void SetOpacity(LayerLevel level, double opacity, uint coverage, CompositeMode mode, LayerOpacity opacityMode)
    {
        if (opacityMode == LayerOpacity.Group && mode != CompositeMode.SourceOver)
        {
            level.Opacity = CoverageRasterizer.FullCoverage;
            level.AlphaFactor = opacity;
            return;
        }

        level.Opacity = coverage;
        level.AlphaFactor = 1;
    }

    /// <summary>Validates the mode of a mask.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The mode is not defined.</exception>
    public static void ValidateMaskMode(MaskMode mode, string paramName)
    {
        if (mode is not (MaskMode.Alpha or MaskMode.Luminance))
            throw new ArgumentOutOfRangeException(paramName, mode, "The mask mode is not valid.");
    }

    /// <summary>Starts the layer of a mask: what it is drawn on (the layer of what it masks) is kept where its drawings are, when it ends.</summary>
    /// <exception cref="ImageResourceLimitException">The image of the layer exceeds the allocation limit.</exception>
    public void PushMask(MaskMode mode)
    {
        var level = PushLayerCore(margin: 0);
        level.Opacity = CoverageRasterizer.FullCoverage;
        level.Mode = CompositeMode.DestinationIn;
        level.Blend = BlendMode.Normal;
        level.Effect = LayerEffect.None;
        level.IsLuminanceMask = mode == MaskMode.Luminance;
    }

    /// <summary>Starts a layer that is blurred when it ends, before it is drawn.</summary>
    /// <param name="sigma">The standard deviation of the blur.</param>
    /// <returns>The session the drawings of the layer are made by: this one, or the one of an image of the plane of the drawing under a projective transformation.</returns>
    /// <exception cref="ArgumentException">The standard deviation is not a finite number.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The standard deviation is negative or too large.</exception>
    /// <exception cref="ImageResourceLimitException">The image of the layer exceeds the allocation limit.</exception>
    public DrawingSession PushBlur(double sigma)
    {
        GaussianKernel.Validate(sigma, nameof(sigma));
        if (_isProjective)
        {
            // Blurred in the plane of the drawing, then seen in perspective
            var session = PushProjectedLayer(GaussianKernel.GetRadius(sigma) + 1);
            try
            {
                return session.PushBlur(sigma);
            }
            catch
            {
                DiscardProjectedLayer();
                throw;
            }
        }

        sigma = ToCanvasBlur(sigma);

        // What is drawn around the pixels the clip can show spreads over them: the layer keeps that much more
        var level = PushLayerCore(Math.Min(GaussianKernel.GetRadius(sigma), Math.Max(Width, Height)));
        level.Opacity = CoverageRasterizer.FullCoverage;
        level.Mode = CompositeMode.SourceOver;
        level.Blend = BlendMode.Normal;
        level.Effect = sigma > 0 ? LayerEffect.Blur : LayerEffect.None;
        level.IsLuminanceMask = false;
        level.BlurSigma = sigma;
        return this;
    }

    /// <summary>
    /// Gets the standard deviation a blur of the drawing has on the canvas: a transformation that enlarges the drawing
    /// blurs it more, by the square root of what it does to an area, or by the factor of a projective transformation
    /// where W is the one of the origin.
    /// </summary>
    private double ToCanvasBlur(double sigma)
        => _isProjective ? Math.Min(sigma * _transformScale, GaussianKernel.MaxSigma)
        : _hasTransform ? Math.Min(sigma * Math.Sqrt(Math.Abs(_transform.Determinant)), GaussianKernel.MaxSigma)
        : sigma;

    /// <summary>Starts a layer whose drawings are drawn with their shadow when it ends.</summary>
    /// <param name="color">The color of the shadow; its alpha is the opacity of the shadow of an opaque drawing.</param>
    /// <param name="offset">The distance from the drawing to its shadow.</param>
    /// <param name="sigma">The standard deviation of the blur of the shadow.</param>
    /// <exception cref="ArgumentException">A coordinate of the offset, or the standard deviation, is not a finite number.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset is beyond the largest coordinate, or the standard deviation is negative or too large.</exception>
    /// <exception cref="ImageResourceLimitException">The image of the layer exceeds the allocation limit.</exception>
    /// <param name="isInner"><see langword="true"/> for a shadow cast on the drawings by what is around them, instead of the one they cast.</param>
    /// <returns>The session the drawings of the layer are made by: this one, or the one of an image of the plane of the drawing under a projective transformation.</returns>
    public DrawingSession PushShadow(Rgba64 color, PointD offset, double sigma, bool isInner = false)
    {
        DrawingGuard.Point(offset, nameof(offset));
        GaussianKernel.Validate(sigma, nameof(sigma));
        if (_isProjective)
        {
            // The shadow is cast in the plane of the drawing, then seen in perspective with it
            var session = PushProjectedLayer(GaussianKernel.GetRadius(sigma) + Math.Max(Math.Abs(offset.X), Math.Abs(offset.Y)) + 1);
            try
            {
                return session.PushShadow(color, offset, sigma, isInner);
            }
            catch
            {
                DiscardProjectedLayer();
                throw;
            }
        }

        if (_hasTransform)
        {
            // The offset is a distance of the drawing, and so is the blur: a transformation that enlarges the drawing
            // moves its shadow further and blurs it more, by the square root of what it does to an area
            offset = _transform.TransformVector(offset);
            sigma = ToCanvasBlur(sigma);
            if (!(double.IsFinite(offset.X) && double.IsFinite(offset.Y)))
                TransformSink.ThrowOutOfRange(double.IsFinite(offset.X) ? offset.Y : offset.X);

            // A shadow moved further than four times the largest coordinate is moved beyond everything the layer can
            // hold, as it is moved that far
            const double Farthest = 4 * DrawingGuard.MaxCoordinate;
            offset = new PointD(Math.Clamp(offset.X, -Farthest, Farthest), Math.Clamp(offset.Y, -Farthest, Farthest));
        }

        // What is drawn around the pixels the clip can show casts a shadow on them: the layer keeps that much more
        var reach = GaussianKernel.GetRadius(sigma) + Math.Ceiling(Math.Max(Math.Abs(offset.X), Math.Abs(offset.Y))) + 1;
        var level = PushLayerCore((int)Math.Min(reach, Math.Max(Width, Height)));
        level.Opacity = CoverageRasterizer.FullCoverage;
        level.Mode = CompositeMode.SourceOver;
        level.Blend = BlendMode.Normal;
        level.Effect = isInner ? LayerEffect.InnerShadow : LayerEffect.Shadow;
        level.IsLuminanceMask = false;
        level.ShadowColor = ToImageColor(color);
        level.ShadowOffsetX = offset.X;
        level.ShadowOffsetY = offset.Y;
        level.BlurSigma = sigma;
        return this;
    }

    /// <summary>
    /// Starts a layer that holds the pixels of a rectangle only: an image of the box of the rectangle on the canvas,
    /// within the bounds of the clip, drawn on by a session of its own, then drawn on what is under it at its place.
    /// </summary>
    /// <returns>The session the drawings of the layer are made by.</returns>
    /// <exception cref="ArgumentException">A coordinate of the rectangle is not a finite number.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The magnitude of a coordinate exceeds 16777216, the opacity is not between 0 and 1, or the operator or the blend mode is not defined.</exception>
    /// <exception cref="ImageResourceLimitException">The image of the layer exceeds the limits of the image that is drawn on.</exception>
    public DrawingSession PushBoundedLayer(RectangleD bounds, double opacity, CompositeMode mode, BlendMode blend, LayerOpacity opacityMode = LayerOpacity.Coverage)
    {
        DrawingGuard.Rectangle(bounds, nameof(bounds));
        if (_isProjective)
        {
            // In perspective, a layer is an image of the plane of the drawing already
            PushLayer(opacity, mode, blend, opacityMode);
            return this;
        }

        var coverage = ImageEvaluator.GetOpacityCoverage(opacity, nameof(opacity));
        if ((uint)mode > (uint)CompositeMode.Plus)
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "The composite mode is not valid.");

        if ((uint)blend > (uint)BlendMode.Luminosity)
            throw new ArgumentOutOfRangeException(nameof(blend), blend, "The blend mode is not valid.");

        ValidateLayerOpacity(opacityMode, nameof(opacityMode));
        _cancellationToken.ThrowIfCancellationRequested();

        // The pixels of the box of the rectangle on the canvas that the clip can show
        var box = ToCanvasBounds(bounds);
        GetClipBounds(out var clipLeft, out var clipTop, out var clipRight, out var clipBottom, out _);
        var left = Math.Max(clipLeft, (int)Math.Clamp(Math.Floor(box.Left), -1, Width + 1));
        var top = Math.Max(clipTop, (int)Math.Clamp(Math.Floor(box.Top), -1, Height + 1));
        var right = Math.Min(clipRight, (int)Math.Clamp(Math.Ceiling(box.Right), -1, Width + 1));
        var bottom = Math.Min(clipBottom, (int)Math.Clamp(Math.Ceiling(box.Bottom), -1, Height + 1));
        var level = PushBoundedLevel(left, top, right, bottom);
        SetOpacity(level, opacity, coverage, mode, opacityMode);
        level.Mode = mode;
        level.Blend = blend;
        level.Effect = LayerEffect.None;
        return level.Bounded!.Session;
    }

    /// <summary>
    /// Starts a layer that holds the pixels of a rectangle of the canvas, which may go beyond it: an image of the
    /// rectangle, drawn on by a session of its own with the transformation of this one, moved to the image.
    /// </summary>
    /// <returns>The level of the layer; its session is <see cref="LayerLevel.Bounded"/>.</returns>
    /// <exception cref="ImageResourceLimitException">The image of the layer exceeds the limits of the image that is drawn on.</exception>
    private LayerLevel PushBoundedLevel(int left, int top, int right, int bottom)
    {
        var bounded = CreateBoundedLayer(left, top, right, bottom);
        if (_layerDepth == _layers.Count)
        {
            _layers.Add(new LayerLevel());
        }

        var level = _layers[_layerDepth];
        level.Bounded = bounded;
        level.AlphaFactor = 1;
        _layerDepth++;
        return level;
    }

    /// <summary>
    /// Creates the image of a rectangle of the canvas, which may go beyond it, and a session of its own that draws on
    /// it with the transformation of this one, moved to the image.
    /// </summary>
    /// <exception cref="ImageResourceLimitException">The image exceeds the limits of the image that is drawn on.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The session and the image are owned by the level of the layer, released by PopLayer.")]
    private BoundedLayer CreateBoundedLayer(int left, int top, int right, int bottom)
    {
        var isEmpty = !(right > left && bottom > top);
        var width = isEmpty ? 1 : right - left;
        var height = isEmpty ? 1 : bottom - top;
        _image.Configuration.Limits.EnsureCanvasWithinLimits(width, height);
        var isWide = !DrawingKernels.HasNarrowWorkingImages(_frames[0].PixelFormat);
        Image image = isWide
            ? new Image<Rgba64>(_image.Configuration, new Size(width, height), _image.Owner.Scope, layoutOptions: null)
            : new Image<Rgba32>(_image.Configuration, new Size(width, height), _image.Owner.Scope, layoutOptions: null);
        DrawingSession? session = null;
        try
        {
            var frame = image.Frames[0];
            session = Begin(image, [frame], [frame.GetStorage()], _cancellationToken);
            InheritRendering(session);

            // The image is moved from the canvas: the largest coordinate is checked where its pixels are on the canvas
            session._originX = _originX + left;
            session._originY = _originY + top;
            InheritWholeCanvas(session, left, top);
            session._clipsGeometry = _clipsGeometry;
            session._isLayerFrame = true;
            session._tracksDrawn = true;
            session._canvasBounds = new Rectangle(_canvasBounds.X - left, _canvasBounds.Y - top, _canvasBounds.Width, _canvasBounds.Height);
            var toImage = AffineTransform.CreateTranslation(-left, -top);
            session.PushTransform(_hasTransform ? _transform.Then(toImage) : toImage);
            return new BoundedLayer(image, session, left, top, isEmpty);
        }
        catch
        {
            session?.Dispose();
            image.Dispose();
            throw;
        }
    }

    /// <summary>Gets a value indicating whether the frames that are drawn on have 16-bit samples already (or floating-point samples, whose paints have 16-bit samples).</summary>
    public bool HasSixteenBitSamples => PixelFormats.GetBitsPerComponent(_frames[0].PixelFormat) > 8;

    /// <summary>
    /// Starts a scope whose drawings are made on a copy of the pixels the clip can show with 16-bit samples (a frame for
    /// each frame that is drawn on), which replaces them when it ends: the colors are rounded to the samples of the
    /// frames once, by <see cref="CompositeMode.Source"/> through the clip.
    /// </summary>
    /// <returns>The session the drawings of the scope are made by.</returns>
    /// <exception cref="ImageResourceLimitException">The copy exceeds the limits of the image that is drawn on.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The session and the image are owned by the level of the layer, released by PopLayer.")]
    public DrawingSession PushPrecisionScope()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        GetClipBounds(out var left, out var top, out var right, out var bottom, out _);
        var isEmpty = !(right > left && bottom > top);
        var width = isEmpty ? 1 : right - left;
        var height = isEmpty ? 1 : bottom - top;
        _image.Configuration.Limits.EnsureCanvasWithinLimits(width, height);
        var image = new Image<Rgba64>(_image.Configuration, new Size(width, height), _image.Owner.Scope, layoutOptions: null);
        DrawingSession? session = null;
        try
        {
            var frames = new ImageFrame[_frames.Length];
            var storages = new PixelStorage[_frames.Length];
            for (var i = 0; i < frames.Length; i++)
            {
                frames[i] = i == 0 ? image.Frames[0] : image.AppendFrameUnchecked();
                storages[i] = frames[i].GetStorage();
            }

            // Each copy starts with the pixels of its frame
            if (!isEmpty)
            {
                using var row = ResampleWeights.Rent<Rgba64>(_image.Owner.Scope, width);
                var pixels = unsafe(MemoryMarshal.Cast<byte, Rgba64>(row.Span))[..width];
                for (var i = 0; i < frames.Length; i++)
                {
                    for (var y = 0; y < height; y++)
                    {
                        _frames[i].ReadRgba64(_storages[i], top + y, left, pixels);
                        var bytes = unsafe(MemoryMarshal.AsBytes(pixels));
                        bytes.CopyTo(storages[i].GetRowSpanCore(y));
                    }
                }
            }

            session = Begin(image, frames, storages, _cancellationToken);
            InheritRendering(session);
            session._originX = _originX + left;
            session._originY = _originY + top;
            InheritWholeCanvas(session, left, top);
            session._clipsGeometry = _clipsGeometry;
            session._isLayerFrame = true;
            session._canvasBounds = new Rectangle(_canvasBounds.X - left, _canvasBounds.Y - top, _canvasBounds.Width, _canvasBounds.Height);
            var toImage = AffineTransform.CreateTranslation(-left, -top);
            if (_hasTransform3D)
            {
                session.PushTransform(_transform3D.Then(toImage));
            }
            else if (_isProjective)
            {
                session.PushTransform(_projection.Then(toImage));
            }
            else
            {
                session.PushTransform(_hasTransform ? _transform.Then(toImage) : toImage);
            }

            if (_layerDepth == _layers.Count)
            {
                _layers.Add(new LayerLevel());
            }

            var level = _layers[_layerDepth];
            level.Bounded = new BoundedLayer(image, session, left, top, isEmpty);
            level.Opacity = CoverageRasterizer.FullCoverage;
            level.AlphaFactor = 1;
            level.Mode = CompositeMode.Source;
            level.Blend = BlendMode.Normal;
            level.Effect = LayerEffect.None;
            _layerDepth++;
            return session;
        }
        catch
        {
            session?.Dispose();
            image.Dispose();
            throw;
        }
    }

    /// <summary>Starts a layer on the pixels the clip can show, and on a margin around them.</summary>
    private LayerLevel PushLayerCore(int margin) => PushLayerCore(margin, frameCount: 1);

    /// <summary>Starts a layer of one or several frames on the pixels the clip can show, and on a margin around them.</summary>
    /// <param name="margin">The pixels around the bounds of the clip that the layer holds too.</param>
    /// <param name="frameCount">The number of frames of the layer: one, or one per frame that is drawn on, when each starts with what is under it.</param>
    private LayerLevel PushLayerCore(int margin, int frameCount)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        GetClipBounds(out var left, out var top, out var right, out var bottom, out _);
        if (_layerDepth == _layers.Count)
        {
            _layers.Add(new LayerLevel());
        }

        var level = _layers[_layerDepth];
        level.AlphaFactor = 1;
        level.VisibleLeft = left;
        level.VisibleTop = top;
        level.VisibleRight = right;
        level.VisibleBottom = bottom;
        if (right > left && bottom > top)
        {
            left = Math.Max(0, left - margin);
            top = Math.Max(0, top - margin);
            right = Math.Min(Width, right + margin);
            bottom = Math.Min(Height, bottom + margin);
        }

        level.Begin(_image, !DrawingKernels.HasNarrowWorkingImages(_frames[0].PixelFormat), Width, Height, left, top, right, bottom, frameCount);
        level.ParentFrames = _frames;
        level.ParentStorages = _storages;
        _frames = level.Frames!;
        _storages = level.Storages!;
        _layerDepth++;

        // What the clip under the layer cannot show is not drawn: a rectangle of whole pixels, which costs nothing.
        // The mask of that clip is applied when the layer is drawn.
        var clip = GetNextLevel();
        clip.Left = left;
        clip.Top = top;
        clip.Right = right;
        clip.Bottom = bottom;
        clip.MaskLevel = -1;
        _clipDepth++;
        return level;
    }

    /// <summary>Ends the layer that was started last, and draws it on what is under it.</summary>
    /// <param name="draw"><see langword="false"/> to discard the layer: the drawing that was made on it failed.</param>
    public void PopLayer(bool draw)
    {
        var level = _layers[--_layerDepth];
        if (level.Group is { } group)
        {
            // A group, or an element of a knockout group: its planes are computed, then drawn
            var groupLayer = level.Bounded!;
            level.Group = null;
            level.Bounded = null;
            PopGroup(level, groupLayer, group, draw);
            return;
        }

        if (level.Bounded is { } bounded)
        {
            // A layer of its own image: its session ends, then the image is drawn at its place
            level.Bounded = null;
            var caster = level.Caster;
            level.Caster = null;
            try
            {
                bounded.Session.Dispose();
                caster?.Session.Dispose();
                if (draw && !bounded.IsEmpty && level.Opacity != 0)
                {
                    var (shiftX, shiftY) = (0, 0);
                    var area = new Rectangle(0, 0, bounded.Image.Width, bounded.Image.Height);
                    if (level.Effect == LayerEffect.Filter)
                    {
                        area = ApplyFilterLayer(bounded, level);
                        if (area.IsEmpty)
                        {
                            // Drawing it would have changed no pixel, but the pixels were about to change
                            RemoveStaleThumbnail();
                            return;
                        }
                    }
                    else if (level.Effect == LayerEffect.FarShadow)
                    {
                        ApplyFarShadow(bounded, caster, level);

                        // A shadow alone is drawn on its own: the layer is the window it is cast from
                        (shiftX, shiftY) = ((DropShadowFilter)level.Filter!).ShadowOnly ? level.CasterShift : default;
                    }

                    DrawBoundedLayer(bounded, level, shiftX, shiftY, area);
                }
            }
            finally
            {
                bounded.Image.Dispose();
                caster?.Image.Dispose();
            }

            return;
        }

        if (level.Projected is { } scope)
        {
            // A layer of an image of the plane of the drawing: it ends in its own session, then the image is drawn in perspective
            level.Projected = null;
            try
            {
                scope.Session.PopLayer(draw);
            }
            catch
            {
                scope.Release();
                throw;
            }

            EndProjectedScope(scope, draw, CompositeMode.SourceOver, BlendMode.Normal);
            return;
        }

        _clipDepth--;
        _frames = level.ParentFrames!;
        _storages = level.ParentStorages!;
        level.ParentFrames = null;
        level.ParentStorages = null;
        var isEmpty = level.Opacity == 0 || level.Right <= level.Left || level.Bottom <= level.Top;
        try
        {
            if (draw && !isEmpty)
            {
                // The pixels of the layer are still held: what changes them comes before they are drawn
                switch (level.Effect)
                {
                    case LayerEffect.Shadow:
                        DrawShadow(level, isInner: false);
                        break;

                    case LayerEffect.InnerShadow:
                        DrawShadow(level, isInner: true);
                        break;

                    case LayerEffect.Blur:
                        BlurLayer(level);
                        break;

                    case LayerEffect.ColorMatrix:
                        FilterLayer(level);
                        break;

                    case LayerEffect.Filter:
                        ApplyFilterLayer(level);
                        break;
                }

                if (level.IsLuminanceMask)
                {
                    ApplyLuminance(level);
                }
            }
        }
        finally
        {
            level.End();
        }

        if (!draw || isEmpty)
            return;

        // The layer is an image at the origin of the canvas: its pixels are those of the canvas, read as they are. A
        // layer of several frames has one for each frame it is drawn on. A transparent pixel changes nothing with an
        // operator that keeps the pixel under a paint without opacity: only the pixels of the layer that may not be
        // transparent are drawn then.
        var bounds = Rectangle.FromLTRB(level.Left, level.Top, level.Right, level.Bottom);
        if (DrawingKernels.IsTransparentPaintInert(level.Mode))
        {
            // The layer may have drawn nothing, or only outside the pixels it can draw on
            var left = Math.Max(bounds.Left, level.DirtyLeft);
            var top = Math.Max(bounds.Top, level.DirtyTop);
            var right = Math.Min(bounds.Right, level.DirtyRight);
            var bottom = Math.Min(bounds.Bottom, level.DirtyBottom);
            if (right <= left || bottom <= top)
            {
                // Drawing it would have changed no pixel, but the pixels were about to change
                RemoveStaleThumbnail();
                return;
            }

            bounds = Rectangle.FromLTRB(left, top, right, bottom);
        }
        else if (_layerDepth != 0)
        {
            // The layer under this one is transparent but where it was drawn on, and nothing is made there from a
            // transparent pixel: it needs the pixels of both, or only its own when the operator keeps no paint outside them
            var under = _layers[_layerDepth - 1];
            var drawn = GetDrawnBounds(under);
            if (level.Mode is not (CompositeMode.DestinationIn or CompositeMode.SourceIn or CompositeMode.Clear))
            {
                drawn = Union(drawn, GetDrawnBounds(level));
            }

            bounds = Rectangle.Intersect(bounds, drawn);
            if (bounds.IsEmpty)
            {
                RemoveStaleThumbnail();
                return;
            }
        }

        var layerFrames = level.Frames!;
        if (layerFrames.Length == 1)
        {
            DrawLayerFrame(layerFrames[0], bounds, level);
            return;
        }

        var frames = _frames;
        var storages = _storages;
        try
        {
            for (var i = 0; i < frames.Length; i++)
            {
                _frames = [frames[i]];
                _storages = [storages[i]];
                DrawLayerFrame(layerFrames[i], bounds, level);
            }
        }
        finally
        {
            _frames = frames;
            _storages = storages;
        }
    }

    /// <summary>
    /// Draws the image of a layer of a rectangle at its place, moved by whole pixels: its frame on every frame, or each
    /// of its frames on its own. Only the pixels of <paramref name="area"/> are drawn: every other pixel of the image is
    /// transparent, which the operator of the layer (source-over) changes nothing with, or it is the whole image.
    /// </summary>
    private void DrawBoundedLayer(BoundedLayer bounded, LayerLevel level, int shiftX, int shiftY, Rectangle area)
    {
        var layerFrames = bounded.Image.Frames;
        var left = bounded.Left + shiftX;
        var top = bounded.Top + shiftY;
        var placement = AffineTransform.CreateTranslation(left, top);
        var bounds = new Rectangle(left + area.Left, top + area.Top, area.Width, area.Height);
        if (layerFrames.Count == 1)
        {
            DrawLayerFrame(layerFrames[0], bounds, level, placement);
            return;
        }

        var frames = _frames;
        var storages = _storages;
        try
        {
            for (var i = 0; i < frames.Length; i++)
            {
                _frames = [frames[i]];
                _storages = [storages[i]];
                DrawLayerFrame(layerFrames[i], bounds, level, placement);
            }
        }
        finally
        {
            _frames = frames;
            _storages = storages;
        }
    }

    /// <summary>Draws a frame of a layer on what is drawn on.</summary>
    private void DrawLayerFrame(ImageFrame frame, Rectangle bounds, LayerLevel level) => DrawLayerFrame(frame, bounds, level, placement: null);

    /// <summary>Draws a frame of a layer on what is drawn on: the pixels of a rectangle of the canvas, or a frame placed by a translation.</summary>
    private void DrawLayerFrame(ImageFrame frame, Rectangle bounds, LayerLevel level, AffineTransform? placement)
    {
        var sink = BeginDeviceFill();
        AddRectangle(sink, bounds);
        sink.End();
        var evaluator = _imagePaint ??= new ImageEvaluator(_image.Owner.Scope);
        evaluator.Prepare(frame, placement is null ? bounds : null, placement ?? AffineTransform.Identity, ImageWrapMode.Transparent, ImageSampling.Nearest, _frames[0], Width, "draw");
        if (level.Opacity != CoverageRasterizer.FullCoverage)
        {
            EnsureCoverageRow();
        }

        if (level.AlphaFactor != 1)
        {
            // The group opacity multiplies the alpha of each pixel of the layer, as the opacity of a brush does
            _alphaRow ??= ResampleWeights.Rent<ushort>(_image.Owner.Scope, 4L * Width);
        }

        if (_rasterizer!.Begin(_edges!, FillRule.NonZero, _cancellationToken))
        {
            Paint(default, evaluator, level.Mode, level.Blend, level.Opacity, level.AlphaFactor);
        }
    }

    /// <summary>Gets the pixels of the frames that the draw calls may have changed outside any layer: the session of a bounded layer tracks them.</summary>
    private Rectangle GetDrawnBounds()
        => _drawnRight > _drawnLeft ? Rectangle.FromLTRB(_drawnLeft, _drawnTop, _drawnRight, _drawnBottom) : Rectangle.Empty;

    /// <summary>Gets the pixels of a layer that may not be transparent.</summary>
    private static Rectangle GetDrawnBounds(LayerLevel level)
        => level.DirtyRight > level.DirtyLeft && level.DirtyBottom > level.DirtyTop ? Rectangle.FromLTRB(level.DirtyLeft, level.DirtyTop, level.DirtyRight, level.DirtyBottom) : Rectangle.Empty;

    /// <summary>Gets the smallest rectangle that contains two rectangles, the empty ones left out.</summary>
    private static Rectangle Union(Rectangle a, Rectangle b)
        => a.IsEmpty ? b : b.IsEmpty ? a : Rectangle.FromLTRB(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

    /// <summary>Records that pixels of what the draw calls paint may have changed: those of the layer of the current depth, if any.</summary>
    private void MarkDrawn(int left, int top, int right, int bottom)
    {
        if (_layerDepth != 0)
        {
            _layers[_layerDepth - 1].MarkDirty(left, top, right, bottom);
        }
        else if (_tracksDrawn && right > left && bottom > top)
        {
            if (_drawnRight <= _drawnLeft)
            {
                (_drawnLeft, _drawnTop, _drawnRight, _drawnBottom) = (left, top, right, bottom);
            }
            else
            {
                _drawnLeft = Math.Min(_drawnLeft, left);
                _drawnTop = Math.Min(_drawnTop, top);
                _drawnRight = Math.Max(_drawnRight, right);
                _drawnBottom = Math.Max(_drawnBottom, bottom);
            }
        }
    }

    /// <summary>
    /// Gets the pixels of one axis whose value a kernel that reads the pixels from <paramref name="before"/> before them
    /// to <paramref name="after"/> after them can take from the pixels that may not be transparent, from
    /// <paramref name="dirtyStart"/> to <paramref name="dirtyEnd"/>. The pixels beyond the bounds are read as those on
    /// the edges: a dirty pixel on an edge reaches every pixel beyond it.
    /// </summary>
    private static (long Start, long End) GetReach(int dirtyStart, int dirtyEnd, int boundsStart, int boundsEnd, long before, long after)
        => (dirtyStart <= boundsStart ? long.MinValue : dirtyStart - after, dirtyEnd >= boundsEnd ? long.MaxValue : dirtyEnd + before);

    /// <summary>Replaces the alpha of the pixels of a layer by their alpha multiplied by their luma.</summary>
    private void ApplyLuminance(LayerLevel level)
    {
        // Only the pixels that may not be transparent can change
        var storage = level.Storages![0];
        var left = Math.Max(level.Left, level.DirtyLeft);
        var count = Math.Min(level.Right, level.DirtyRight) - left;
        var bottom = Math.Min(level.Bottom, level.DirtyBottom);
        if (count <= 0)
            return;

        for (var y = Math.Max(level.Top, level.DirtyTop); y < bottom; y++)
        {
            if ((y & 63) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            var row = storage.GetRowSpanCore(y);
            if (storage.BytesPerPixel == 8)
            {
                foreach (ref var pixel in unsafe(MemoryMarshal.Cast<byte, Rgba64>(row)).Slice(left, count))
                {
                    if (pixel.A != 0)
                    {
                        pixel.A = (ushort)((((ulong)pixel.A * PixelConverter.Luma(pixel.R, pixel.G, pixel.B, ushort.MaxValue)) + (ushort.MaxValue / 2)) / ushort.MaxValue);
                    }
                }
            }
            else
            {
                foreach (ref var pixel in unsafe(MemoryMarshal.Cast<byte, Rgba32>(row)).Slice(left, count))
                {
                    if (pixel.A != 0)
                    {
                        pixel.A = (byte)(((pixel.A * PixelConverter.Luma(pixel.R, pixel.G, pixel.B, byte.MaxValue)) + (byte.MaxValue / 2)) / byte.MaxValue);
                    }
                }
            }
        }
    }

    private void DisposeLayers()
    {
        // A session that ends inside a layer leaves what it was drawing on as the frames of the image
        while (_layerDepth > 0)
        {
            var level = _layers[--_layerDepth];
            if (level.Projected is { } scope)
            {
                level.Projected = null;
                scope.Release();
                continue;
            }

            _frames = level.ParentFrames!;
            _storages = level.ParentStorages!;
            level.End();
        }

        foreach (var level in _layers)
        {
            level.Dispose();
        }

        _layers.Clear();
        DisposeShadows();
        DisposeBlur();
        DisposeEffectScratch();
        DisposeFilterEffects();
        _glyphMasks?.Dispose();
        _glyphMasks = null;
    }

    /// <summary>What changes the pixels of a layer, or is drawn with it, when it ends.</summary>
    private enum LayerEffect : byte
    {
        None,
        Shadow,
        InnerShadow,
        Blur,
        ColorMatrix,
        Filter,
        FarShadow,
    }

    /// <summary>A layer of the stack: its image, what was drawn on before it started, and how it is drawn when it ends.</summary>
    private sealed class LayerLevel : IDisposable
    {
        private Image? _image;
        private long[]? _tokens;

        public ImageFrame[]? Frames { get; private set; }

        public PixelStorage[]? Storages { get; private set; }

        public ImageFrame[]? ParentFrames { get; set; }

        public PixelStorage[]? ParentStorages { get; set; }

        public uint Opacity { get; set; }

        /// <summary>Gets or sets the factor of the alpha of the pixels of the layer when it is drawn: the group opacity of an operator other than source-over, or 1.</summary>
        public double AlphaFactor { get; set; } = 1;

        /// <summary>Gets or sets the session on an image of the plane of the drawing the layer is drawn by, under a projective transformation; the other properties are then not used.</summary>
        public ProjectedScope? Projected { get; set; }

        /// <summary>Gets or sets the session on an image of the rectangle the layer holds, and where that image is on the canvas; only the opacity, the operator and the blend mode are then used.</summary>
        public BoundedLayer? Bounded { get; set; }

        /// <summary>Gets or sets the state of the group, or of the element of a knockout group, whose planes are the image of <see cref="Bounded"/>.</summary>
        public GroupState? Group { get; set; }

        public CompositeMode Mode { get; set; }

        public BlendMode Blend { get; set; }

        /// <summary>Gets or sets what changes the pixels of the layer, or is drawn with it, when it ends.</summary>
        public LayerEffect Effect { get; set; }

        /// <summary>Gets or sets a value indicating whether the alpha of the layer is multiplied by its luma when it ends.</summary>
        public bool IsLuminanceMask { get; set; }

        public Rgba64 ShadowColor { get; set; }

        public double ShadowOffsetX { get; set; }

        public double ShadowOffsetY { get; set; }

        /// <summary>Gets or sets the color matrix the pixels of the layer go through when it ends.</summary>
        public ColorMatrix? Matrix { get; set; }

        /// <summary>Gets or sets the filter the pixels of the layer go through when it ends.</summary>
        public Filter? Filter { get; set; }

        /// <summary>Gets or sets the largest value the result of a drop shadow cast from far away is rounded to a multiple of the inverse of (<see cref="QuantizeFilter"/>); 0 when it is not rounded.</summary>
        public int FarShadowQuantization { get; set; }

        /// <summary>Gets or sets the scales of the lengths of <see cref="Filter"/> along x and along y.</summary>
        public (double X, double Y) FilterScale { get; set; }

        /// <summary>Gets or sets the image a drop shadow cast from far away is cast from, once the callback has drawn on it (<see cref="NextFilterPass"/>).</summary>
        public BoundedLayer? Caster { get; set; }

        /// <summary>Gets or sets a value indicating whether the callback has yet to draw on the window of <see cref="CasterWindow"/>.</summary>
        public bool IsCasterPending { get; set; }

        /// <summary>Gets or sets the pixels of the canvas a drop shadow cast from far away is cast from; empty when it is cast from beyond anything that can be drawn.</summary>
        public Rectangle CasterWindow { get; set; }

        /// <summary>Gets or sets the whole part of the offset of a drop shadow cast from far away, in pixels of the canvas.</summary>
        public (int X, int Y) CasterShift { get; set; }

        /// <summary>Gets or sets the rest of the offset of a drop shadow cast from far away, from 0 to 1 along each axis.</summary>
        public (double X, double Y) CasterResidual { get; set; }

        /// <summary>Gets or sets the standard deviation of the blur of the shadow of the layer, or of the layer itself.</summary>
        public double BlurSigma { get; set; }

        /// <summary>Gets or sets the left of the pixels the clip the layer started under can show: the layer is drawn on them only.</summary>
        public int VisibleLeft { get; set; }

        public int VisibleTop { get; set; }

        public int VisibleRight { get; set; }

        public int VisibleBottom { get; set; }

        /// <summary>Gets the pixels of the layer that can be drawn on: the bounds of the clip it started under, and for a shadow what is around them and casts a shadow on them.</summary>
        public int Left { get; private set; }

        public int Top { get; private set; }

        public int Right { get; private set; }

        public int Bottom { get; private set; }

        /// <summary>
        /// Gets the left of the pixels of the image of the layer that may not be transparent black: every pixel outside
        /// <see cref="DirtyLeft"/>, <see cref="DirtyTop"/>, <see cref="DirtyRight"/> and <see cref="DirtyBottom"/> is.
        /// </summary>
        public int DirtyLeft { get; private set; }

        public int DirtyTop { get; private set; }

        public int DirtyRight { get; private set; }

        public int DirtyBottom { get; private set; }

        /// <summary>Records that pixels of the image of the layer may no longer be transparent black.</summary>
        public void MarkDirty(int left, int top, int right, int bottom)
        {
            if (right <= left || bottom <= top)
                return;

            if (DirtyRight <= DirtyLeft)
            {
                DirtyLeft = left;
                DirtyTop = top;
                DirtyRight = right;
                DirtyBottom = bottom;
                return;
            }

            DirtyLeft = Math.Min(DirtyLeft, left);
            DirtyTop = Math.Min(DirtyTop, top);
            DirtyRight = Math.Max(DirtyRight, right);
            DirtyBottom = Math.Max(DirtyBottom, bottom);
        }

        /// <summary>Creates the image of the layer if it has none, makes its pixels transparent, and holds them until <see cref="End"/>.</summary>
        public void Begin(Image owner, bool isWide, int width, int height, int left, int top, int right, int bottom, int frameCount)
        {
            if (_image is null)
            {
                Image image = isWide
                    ? new Image<Rgba64>(owner.Configuration, new Size(width, height), owner.Owner.Scope, layoutOptions: null)
                    : new Image<Rgba32>(owner.Configuration, new Size(width, height), owner.Owner.Scope, layoutOptions: null);
                _image = image;
            }

            // A frame per frame that is drawn on when each one starts with what is under it: added once, and kept
            while (_image.Frames.Count < frameCount)
            {
                _image.AppendFrame();
            }

            if (Frames is null || Frames.Length != frameCount)
            {
                Frames = new ImageFrame[frameCount];
                Storages = new PixelStorage[frameCount];
                _tokens = new long[frameCount];
                for (var i = 0; i < frameCount; i++)
                {
                    Frames[i] = _image.Frames[i];
                    Storages[i] = Frames[i].GetStorage();
                }
            }

            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
            for (var i = 0; i < frameCount; i++)
            {
                _tokens![i] = Storages![i].AcquireLease().Token;
            }

            // A new frame is transparent; the pixels the previous layer of this depth may have changed are cleared, on
            // every frame of the image: a layer of fewer frames leaves the others as they were
            if (DirtyRight > DirtyLeft)
            {
                for (var i = 0; i < _image.Frames.Count; i++)
                {
                    var storage = _image.Frames[i].GetStorage();
                    var bytesPerPixel = storage.BytesPerPixel;
                    for (var y = DirtyTop; y < DirtyBottom; y++)
                    {
                        storage.GetRowSpanCore(y).Slice(DirtyLeft * bytesPerPixel, (DirtyRight - DirtyLeft) * bytesPerPixel).Clear();
                    }
                }
            }

            DirtyLeft = DirtyTop = DirtyRight = DirtyBottom = 0;
        }

        /// <summary>Releases the pixels of the layer: they can be read to draw it.</summary>
        public void End()
        {
            if (_tokens is null)
                return;

            for (var i = 0; i < _tokens.Length; i++)
            {
                if (_tokens[i] != 0)
                {
                    var storage = Storages![i];
                    storage.Owner.ReleaseLease(storage, _tokens[i]);
                    _tokens[i] = 0;
                }
            }
        }

        public void Dispose()
        {
            End();
            if (Group is { } group)
            {
                group.Mask?.Session.Dispose();
                group.Mask?.Image.Dispose();
                group.Mask = null;
                if (!group.IsElement)
                {
                    group.Backdrop?.Dispose();
                    group.Backdrop = null;
                }

                Group = null;
            }

            if (Bounded is { } bounded)
            {
                bounded.Session.Dispose();
                bounded.Image.Dispose();
                Bounded = null;
            }

            if (Caster is { } caster)
            {
                caster.Session.Dispose();
                caster.Image.Dispose();
                Caster = null;
            }

            _image?.Dispose();
            _image = null;
            Frames = null;
            Storages = null;
            DirtyLeft = DirtyTop = DirtyRight = DirtyBottom = 0;
        }
    }

    /// <summary>The image of a layer that holds the pixels of a rectangle, the session that draws on it, and the pixel of the canvas its first pixel is.</summary>
    private sealed class BoundedLayer(Image image, DrawingSession session, int left, int top, bool isEmpty)
    {
        public Image Image { get; } = image;

        public DrawingSession Session { get; } = session;

        public int Left { get; } = left;

        public int Top { get; } = top;

        /// <summary>Gets a value indicating whether the layer holds no pixel of the canvas: it is not drawn.</summary>
        public bool IsEmpty { get; } = isEmpty;
    }
}
