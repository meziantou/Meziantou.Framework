namespace Meziantou.Framework.Imaging.Internals;

/// <summary>Receives the contours of a flattened path, as straight segments.</summary>
internal abstract class PathSink
{
    /// <summary>
    /// Gets or sets the factor by which what the sink receives is enlarged before it is drawn: 1 unless a
    /// transformation follows. Curves are flattened that much finer, so that their chords stay within the tolerance on
    /// the canvas.
    /// </summary>
    public double Scale { get; set; } = 1;

    /// <summary>
    /// Gets or sets the largest distance between a curve and its chords on the canvas: <see cref="PathFlattener.Tolerance"/>,
    /// unless the drawing asks for a finer one.
    /// </summary>
    public double Tolerance { get; set; } = PathFlattener.Tolerance;

    /// <summary>
    /// Gets or sets the projective transformation what the sink receives goes through before it is drawn, with the
    /// part of the canvas that is seen, or <see langword="null"/>: the factor by which it enlarges a length then depends
    /// on the position, and <see cref="GetScale"/> bounds it on the part of the plane a curve is in.
    /// </summary>
    public ProjectiveView? Projection { get; set; }

    /// <summary>
    /// Gets or sets the part of the canvas that is seen through the transformation that follows, or <see langword="null"/>:
    /// a curve that the transformation would cut into more than <see cref="PathFlattener.MaxUniformSegmentCount"/> chords
    /// is cut finely only where it is seen, as under a <see cref="Projection"/>.
    /// </summary>
    public ProjectiveView? LargeCurveView { get; set; }

    /// <summary>
    /// Gets the factor by which what is drawn in a rectangle is enlarged at most before it is drawn: <see cref="Scale"/>,
    /// unless there is a <see cref="Projection"/>.
    /// </summary>
    public double GetScale(double minX, double minY, double maxX, double maxY)
        => Projection is { } projection ? projection.GetScale(minX, minY, maxX, maxY) : Scale;

    /// <summary>
    /// Gets the factor by which what is drawn from the inside of a part of a curve is enlarged at most before it is
    /// drawn: the part is in a rectangle, and its tangents in the cone of three directions (see
    /// <see cref="ProjectiveView.GetCurveScale"/>). It is <see cref="Scale"/>, unless there is a <see cref="Projection"/>.
    /// </summary>
    public double GetCurveScale(double minX, double minY, double maxX, double maxY, double ax, double ay, double bx, double by, double cx, double cy)
        => Projection is { } projection ? projection.GetCurveScale(minX, minY, maxX, maxY, ax, ay, bx, by, cx, cy) : Scale;

    /// <summary>
    /// Gets the factor by which what is drawn in a rectangle at one of the ends of a curve is enlarged at most before it
    /// is drawn: what <see cref="GetScale"/> gives, with <see cref="ProjectiveView.EndReach"/> around the rectangle.
    /// </summary>
    public double GetEndScale(double minX, double minY, double maxX, double maxY)
        => Projection is { } projection ? projection.GetEndScale(minX, minY, maxX, maxY) : Scale;

    /// <summary>Starts a contour; the previous contour, if any, ends open.</summary>
    public abstract void MoveTo(double x, double y);

    /// <summary>Adds a segment from the current point.</summary>
    /// <param name="x">The horizontal coordinate of the end point.</param>
    /// <param name="y">The vertical coordinate of the end point.</param>
    /// <param name="smooth">
    /// <see langword="true"/> when the segment continues the curve of the previous segment: the vertex between them was
    /// created by flattening and is not a corner of the path.
    /// </param>
    public abstract void LineTo(double x, double y, bool smooth);

    /// <summary>Closes the contour with a segment to its first point.</summary>
    /// <param name="smooth"><see langword="true"/> when the contour is a closed curve: neither end of the closing segment is a corner of the path.</param>
    public abstract void Close(bool smooth);

    /// <summary>Ends the path; the current contour, if any, ends open.</summary>
    public abstract void End();
}
