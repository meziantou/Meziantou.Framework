using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Drawing;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>The transformation of the canvas: what places the drawings of a callback on the pixels.</content>
/// <remarks>
/// <para>
/// <b>Contract.</b> While a transformation lasts, a draw call draws what it would draw without it, transformed: the
/// shape, the stroke of a pen (stroked as the path is given, then transformed, so that the pen is transformed with the
/// path; a pen whose <see cref="Pen.ScalesWithTransform"/> is off strokes the transformed path instead), the gradient
/// or the image of a brush, each glyph of a text with its paints, an image, the path of a clip, and the offset and the blur of a shadow. A transformation that starts inside another one applies first. What has no
/// shape of its own is not transformed: filling or clearing the whole canvas, and drawing a layer when it ends.
/// </para>
/// <para>
/// A shape is flattened as it is given, by chords closer to its curves by the largest factor the transformation
/// enlarges a length by (<see cref="PathSink.Scale"/>), then its vertices are transformed: on the canvas, the chords
/// stay within the tolerance of every curve. A vertex that the transformation moves beyond the largest coordinate is
/// rejected, before any pixel of the call changes.
/// </para>
/// <para>
/// <b>Projective transformations.</b> A transformation whose <c>W</c> is not 1 everywhere places the drawing in
/// perspective. A shape is flattened by chords closer to its curves by a bound of what the transformation does on the
/// rectangle of each curve (<see cref="PathSink.GetScale"/>), then each contour, or each piece of a stroke, is cut
/// where it has no image or an image beyond the largest coordinate (<see cref="ProjectiveSink"/>): nothing is rejected.
/// The paints of the brushes and the images are read through the inverse of the transformation, and what is beyond
/// the horizon has no color. What has a size in the drawing that is not the size of a shape (the blur and the offset
/// of a shadow, a blur, the glyphs a font draws with its own colors) is drawn on an image of the plane of the drawing
/// (<see cref="BeginProjectedScope"/>), then that image is drawn in perspective. On that image, the geometry goes
/// through a <see cref="ProjectiveSink"/> too: what its scale moves beyond the largest coordinate is cut, not rejected.
/// </para>
/// <para>
/// <b>Transformations of space</b> (<see cref="Transform3D"/>) are combined with each other in three dimensions, so
/// that a transformation inside another one keeps what it does to z; a transformation of the plane inside one of them
/// is combined as the transformation of space it is. The plane of the drawing is then <c>z = 0</c>.
/// </para>
/// <para>Without transformation, nothing here is used: the draw calls are, bit for bit, what they are without this file.</para>
/// </remarks>
internal sealed partial class DrawingSession
{
    private readonly List<TransformState> _transforms = [];
    private TransformSink? _transformSink;
    private ProjectiveSink? _projectiveSink;
    private ProjectiveSink? _strokeProjectiveSink;
    private bool _hasTransform;
    private AffineTransform _transform;
    private Affine2D _transformMatrix;
    private double _transformScale = 1;

    // A transformation that is not affine: _hasTransform is false, and every use of the transformation reads this one
    private bool _isProjective;
    private ProjectiveTransform _projection;
    private ProjectiveView _projectionView;

    // A session on an image of the plane (BeginProjectedScope): its affine transformation is applied as a projective
    // one is, the geometry cut at the largest coordinate instead of rejected, as the perspective it stands for does
    private bool _clipsGeometry;

    // Where the frames of a session on the image of a layer of a rectangle are on the canvas: the largest coordinate is
    // checked on the canvas, so that the layer rejects what the canvas rejects
    private double _originX;

    // The pixels of the canvas in the frame of the session: the frame, unless it is the image of a layer that holds pixels
    // beyond the canvas
    private Rectangle _canvasBounds;

    // The canvas that this one is a part of, in the pixels of this one, or null: the curves are cut as they are on it
    private Rectangle? _wholeCanvas;
    private double _originY;

    // A session on the image of a layer of a rectangle, whose transformation starts with the translation to that image
    private bool _isLayerFrame;

    /// <summary>
    /// Gets a value indicating whether the vertices placed by the transformation are checked against the largest
    /// coordinate: not on the image of a layer of a rectangle when the transformation is only its translation, as the
    /// canvas does not check what it does not transform.
    /// </summary>
    private bool IsRangeChecked => !(_isLayerFrame && _transform.M11 == 1 && _transform.M12 == 0 && _transform.M21 == 0 && _transform.M22 == 1);

    // The transformation of space the current one comes from, which the next ones are combined with
    private bool _hasTransform3D;
    private Transform3D _transform3D;

    /// <summary>Starts a transformation, inside the current one: the draw calls that follow are transformed by it, then by the current one.</summary>
    /// <exception cref="ArgumentException">A coefficient of the combined transformation is not a finite number.</exception>
    public void PushTransform(AffineTransform transform)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_isProjective || _hasTransform3D)
        {
            PushTransform((ProjectiveTransform)transform);
            return;
        }

        var combined = transform.Then(_transform);
        _transforms.Add(GetState());
        SetTransform(combined);
    }

    /// <summary>Starts a projective transformation, inside the current one.</summary>
    /// <exception cref="ArgumentException">A coefficient of the combined transformation is not a finite number.</exception>
    public void PushTransform(ProjectiveTransform transform)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (!_isProjective && !_hasTransform3D && transform.TryGetExactAffine(out var affine))
        {
            PushTransform(affine);
            return;
        }

        if (_hasTransform3D)
        {
            PushTransform((Transform3D)transform);
            return;
        }

        var combined = transform.Then(GetProjection());
        _transforms.Add(GetState());
        SetProjection(combined);
    }

    /// <summary>Starts a transformation of space, inside the current one: they are combined in three dimensions.</summary>
    /// <exception cref="ArgumentException">A coefficient of the combined transformation is not a finite number.</exception>
    public void PushTransform(Transform3D transform)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var current = _hasTransform3D ? _transform3D : (Transform3D)GetProjection();
        var combined = transform.Then(current);
        _transforms.Add(GetState());
        SetProjection(combined.ToProjectiveTransform());
        _hasTransform3D = true;
        _transform3D = combined;
    }

    /// <summary>Ends the transformation that was started last.</summary>
    public void PopTransform()
    {
        var previous = _transforms[^1];
        _transforms.RemoveAt(_transforms.Count - 1);
        if (previous.IsProjective)
        {
            SetProjection(previous.Projection);
        }
        else
        {
            SetTransform(previous.Affine);
        }

        _hasTransform3D = previous.Has3D;
        _transform3D = previous.Transform3D;
    }

    private TransformState GetState() => new(_transform, _isProjective, _projection, _hasTransform3D, _transform3D);

    /// <summary>Gets the current transformation, as a projective one.</summary>
    private ProjectiveTransform GetProjection() => _isProjective ? _projection : _transform;

    private void SetTransform(AffineTransform transform)
    {
        _isProjective = false;
        _projection = default;
        _transform = transform;
        _hasTransform = !transform.IsIdentity;
        _transformMatrix = new Affine2D(transform.M11, transform.M12, transform.M21, transform.M22, transform.OffsetX, transform.OffsetY);
        _transformScale = _hasTransform ? PathFlattener.GetLargestRadius(transform.M11, transform.M12, transform.M21, transform.M22) : 1;
    }

    private void SetProjection(ProjectiveTransform transform)
    {
        // A transformation whose W is the same positive number everywhere is affine: the paths of an affine one are faster
        transform = transform.Normalize();
        if (transform.TryGetExactAffine(out var affine))
        {
            SetTransform(affine);
            return;
        }

        _isProjective = true;
        _projection = transform;

        // A pixel around the canvas is seen: what covers part of a pixel on the edge
        _projectionView = CreateView(transform);
        _hasTransform = false;
        _transform = default;
        _transformMatrix = default;
        _transformScale = GetLocalScale(_wholeCanvas is { } whole ? transform.Then(AffineTransform.CreateTranslation(-whole.Left, -whole.Top)) : transform);
    }

    /// <summary>
    /// Declares that the canvas is a part of another one (a band of its rows): the curves under a transformation are cut
    /// as they are on the whole canvas, so that the part has the pixels of the whole canvas. Called before the first transformation.
    /// </summary>
    /// <param name="whole">The rectangle of the whole canvas, in the pixels of this one.</param>
    internal void SetWholeCanvas(Rectangle whole) => _wholeCanvas = whole;

    /// <summary>Gives the session of the image of a layer, at a position of the canvas, the whole canvas of this one.</summary>
    private void InheritWholeCanvas(DrawingSession session, int left, int top)
    {
        if (_wholeCanvas is { } whole)
        {
            session._wholeCanvas = new Rectangle(whole.X - left, whole.Y - top, whole.Width, whole.Height);
        }
    }

    private ProjectiveView CreateView(in ProjectiveTransform transform)
        => _wholeCanvas is { } whole ? ProjectiveView.CreateForPart(transform, whole) : new ProjectiveView(transform, -1, -1, Width + 1, Height + 1, reach: 0);

    /// <summary>
    /// Gets the factor a projective transformation enlarges the drawing by where <c>W</c> is the one of the origin: the
    /// largest singular value of its linear part divided by <c>|M33|</c>, brought between 1/1024 and 1024. It is the
    /// resolution of the images of the plane of the drawing (<see cref="BeginProjectedScope"/>), of the tiles of the patterns,
    /// and what a blur of the canvas is multiplied by.
    /// </summary>
    private static double GetLocalScale(in ProjectiveTransform transform)
    {
        var scale = PathFlattener.GetLargestRadius(transform.M11, transform.M12, transform.M21, transform.M22) / Math.Abs(transform.M33);
        return scale >= 1.0 / 1024 ? (scale <= 1024 ? scale : 1024) : 1.0 / 1024;
    }

    /// <summary>Gets the transformation that places on the canvas what a transformation of a brush or of an image places on the drawing.</summary>
    private AffineTransform ToCanvas(AffineTransform transform) => _hasTransform ? transform.Then(_transform) : transform;

    /// <summary>Gets the transformation that places on the canvas what a transformation of a brush or of an image places on the drawing, projective or not.</summary>
    private ProjectiveTransform ToCanvasProjection(AffineTransform transform) => _isProjective ? ((ProjectiveTransform)transform).Then(_projection) : ToCanvas(transform);

    /// <summary>Gets the transformation that places a glyph on the canvas, from the one that places it in the drawing.</summary>
    private Affine2D ToCanvas(in Affine2D placement)
        => _hasTransform ? _transformMatrix.Then([placement.A, placement.B, placement.C, placement.D, placement.Tx, placement.Ty]) : placement;

    /// <summary>Gets a rectangle of the canvas that contains what a rectangle of the drawing becomes.</summary>
    private RectangleD ToCanvasBounds(RectangleD bounds)
    {
        if (_isProjective)
            return RectangleD.FromLTRB(-DrawingGuard.MaxCoordinate, -DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate);

        if (!_hasTransform)
            return bounds;

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;
        for (var corner = 0; corner < 4; corner++)
        {
            var x = (corner & 1) == 0 ? bounds.Left : bounds.Right;
            var y = (corner & 2) == 0 ? bounds.Top : bounds.Bottom;
            var px = _transformMatrix.TransformX(x, y);
            var py = _transformMatrix.TransformY(x, y);
            minX = Math.Min(minX, px);
            minY = Math.Min(minY, py);
            maxX = Math.Max(maxX, px);
            maxY = Math.Max(maxY, py);
        }

        // Written so that a value that is not a number gives the largest rectangle: the edges say what is inside
        if (!(minX <= maxX && minY <= maxY))
            return RectangleD.FromLTRB(-DrawingGuard.MaxCoordinate, -DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate);

        // Only the edges out of the range are moved: a rectangle that is far from the canvas stays far from it
        return RectangleD.FromLTRB(
            Math.Clamp(minX, -DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate),
            Math.Clamp(minY, -DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate),
            Math.Clamp(maxX, -DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate),
            Math.Clamp(maxY, -DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate));
    }

    /// <summary>
    /// Gets a rectangle of the canvas that contains the image of a rectangle under the projective transformation: the
    /// bounds of the images of its corners when they are all in front of the viewer (W is positive on the whole rectangle,
    /// whose image is then the convex quadrilateral of theirs), or the largest rectangle.
    /// </summary>
    private RectangleD ToProjectedBounds(RectangleD bounds)
    {
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;
        for (var corner = 0; corner < 4; corner++)
        {
            var x = (corner & 1) == 0 ? bounds.Left : bounds.Right;
            var y = (corner & 2) == 0 ? bounds.Top : bounds.Bottom;
            var w = _projection.TransformW(x, y);
            if (!(w > 0))
                return RectangleD.FromLTRB(-DrawingGuard.MaxCoordinate, -DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate);

            var px = _projection.TransformX(x, y) / w;
            var py = _projection.TransformY(x, y) / w;
            minX = Math.Min(minX, px);
            minY = Math.Min(minY, py);
            maxX = Math.Max(maxX, px);
            maxY = Math.Max(maxY, py);
        }

        // Written so that a value that is not a number gives the largest rectangle; one pixel around it for the rounding
        if (!(minX >= -DrawingGuard.MaxCoordinate && minY >= -DrawingGuard.MaxCoordinate && maxX <= DrawingGuard.MaxCoordinate && maxY <= DrawingGuard.MaxCoordinate))
            return RectangleD.FromLTRB(-DrawingGuard.MaxCoordinate, -DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate, DrawingGuard.MaxCoordinate);

        return RectangleD.FromLTRB(minX - 1, minY - 1, maxX + 1, maxY + 1);
    }

    /// <summary>Gets a value indicating whether the geometry goes through a <see cref="ProjectiveSink"/>: under a projective transformation, or any transformation of an image of the plane.</summary>
    private bool UsesProjectiveGeometry => _isProjective || (_clipsGeometry && _hasTransform);

    /// <summary>Gets the transformation of the geometry and the part of the canvas that is seen, when <see cref="UsesProjectiveGeometry"/>.</summary>
    private ProjectiveView GeometryView => _isProjective ? _projectionView : CreateView(_transform);

    /// <summary>Gets the sink of a fill whose shape is given in the coordinates of the drawing.</summary>
    private PathSink BeginFill() => BeginFill(BeginDeviceFill());

    /// <summary>Gets the sink of a fill whose shape is given in the coordinates of the drawing, for a sink that receives it in the pixels of the canvas.</summary>
    private PathSink BeginFill(PathSink sink)
    {
        if (UsesProjectiveGeometry)
        {
            var projected = _projectiveSink ??= new ProjectiveSink();
            projected.Configure(sink, GeometryView, isPolyline: false);
            projected.Tolerance = _curveTolerance;
            projected.CancellationToken = _cancellationToken;
            return projected;
        }

        if (!_hasTransform)
            return sink;

        var transformed = _transformSink ??= new TransformSink();
        transformed.Configure(sink, _transformMatrix, _transformScale, _originX, _originY, IsRangeChecked);
        transformed.Tolerance = _curveTolerance;
        transformed.CancellationToken = _cancellationToken;

        // A transformation that enlarges a length more than a projection ever cuts a curve finer for makes the curves
        // far larger than the canvas: cut uniformly for the whole factor, a single glyph would get millions of chords
        // (the most a curve gets, 2^24), nearly all of them beyond the canvas. The flattener then cuts finely only what
        // is seen (ProjectiveView): the chords of a part of a curve that is not seen stay in the convex hull of its
        // control points, so they do not change a pixel of the canvas. The vertices still go through the transformation,
        // its range and its checks.
        // Below that factor, a curve that would still get more chords than a canvas needs is cut the same way
        transformed.Projection = _transformScale > ProjectiveView.MaxScale ? GeometryView : null;
        transformed.LargeCurveView = _transformScale > 1 ? GeometryView : null;
        return transformed;
    }

    /// <summary>Gives a sink that receives the coordinates of the drawing the factor its curves are cut finer by.</summary>
    /// <param name="sink">The sink.</param>
    /// <param name="reach">The distance in the drawing around a curve that what is drawn from it can reach.</param>
    /// <param name="endReach">The distance in the drawing around the ends of a curve that what is drawn from it can reach.</param>
    private void SetDrawingScale(PathSink sink, double reach, double endReach)
    {
        sink.Scale = _transformScale;
        sink.Tolerance = _curveTolerance;
        sink.Projection = UsesProjectiveGeometry ? GeometryView.Inflate(0, reach, endReach) : null;
        sink.CancellationToken = _cancellationToken;
    }

    /// <summary>
    /// Makes the curves that a transformation enlarges far beyond the canvas be cut finely only where their stroke is
    /// seen: a curve cut uniformly for the whole factor would get millions of chords, each one a piece of the stroke. The
    /// strokes whose curves get fewer chords (<see cref="PathFlattener.MaxUniformSegmentCount"/>) are cut as they always are.
    /// </summary>
    /// <param name="sink">The sink the curves are sent to.</param>
    /// <param name="pen">The pen, which the transformation enlarges with the path.</param>
    /// <param name="widthFactor">What the width of the pen is multiplied by.</param>
    /// <param name="isCurveDrawn">Whether the path is the border of a clip too.</param>
    private void SetLargeCurves(PathSink sink, Pen pen, double widthFactor, bool isCurveDrawn)
    {
        if (!(_hasTransform && _transformScale > 1))
        {
            // Not enlarged: the coordinates bound the chords of a curve
            sink.LargeCurveView = null;
            return;
        }

        // The markers are drawn at the ends of the path: they are not around the inside of its curves
        var half = pen.StrokeWidth * widthFactor / 2;
        var reach = pen.LineCap == LineCap.Square ? half * Math.Sqrt(2) : half;
        var view = GeometryView.Inflate(0, reach, pen.GetStrokeReach(widthFactor));
        var keepsLengths = pen.IsDashed || pen.HasMarkers;
        if (!keepsLengths || pen.LineCap != LineCap.Round)
        {
            view = view.WithOutline(half, keepsLengths && pen.LineCap == LineCap.Square ? half : 0, isCurveDrawn);
        }

        SetLargeCurves(sink, view, keepsLengths);
    }

    /// <summary>Makes the curves that a transformation enlarges far beyond the canvas be cut finely only where a view sees them.</summary>
    /// <param name="sink">The sink the curves are sent to.</param>
    /// <param name="view">What is seen of a curve and of what is drawn around it.</param>
    /// <param name="keepsLengths">Whether what is drawn depends on the length of the parts of a curve that are not seen.</param>
    private void SetLargeCurves(PathSink sink, in ProjectiveView view, bool keepsLengths)
    {
        sink.LargeCurveView = _hasTransform && _transformScale > 1 ? view.WithoutMaxScale() : null;
        sink.KeepsLargeCurveLengths = keepsLengths;
        sink.LimitsLargeCurveParts = true;
    }

    /// <summary>A transformation of the stack, as it was before the one that follows it started.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TransformState(AffineTransform Affine, bool IsProjective, ProjectiveTransform Projection, bool Has3D, Transform3D Transform3D);
}
