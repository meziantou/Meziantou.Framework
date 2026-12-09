namespace Meziantou.Framework.VectorGraphics;

/// <summary>Builds a <see cref="PathData"/>.</summary>
public sealed class PathBuilder
{
    // The distance of the control points of a cubic Bézier curve that approximates a quarter of a circle of radius 1
    private const double Kappa = 0.5522847498307936;

    // 1024 commands are 64 KB: the chunks are not allocated on the large object heap
    private const int MaxChunkLength = 1024;

    // The commands are in chunks that are never copied when the builder grows: the full chunks, then the current one
    private List<(PathCommand[] Commands, int Count)>? _fullChunks;
    private int _fullChunksCount;
    private PathCommand[] _commands = [];
    private int _count;

    /// <summary>Initializes a new instance of the <see cref="PathBuilder"/> class.</summary>
    public PathBuilder()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PathBuilder"/> class, with room for a number of commands.</summary>
    /// <param name="capacity">
    /// The number of commands the builder holds before it allocates more memory. When the path has exactly this number of
    /// commands, <see cref="Build"/> does not copy them.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative.</exception>
    /// <remarks>
    /// <see cref="MoveTo"/>, <see cref="LineTo"/>, <see cref="CubicTo"/>, <see cref="QuadraticTo"/>, <see cref="ArcTo"/>
    /// and <see cref="Close"/> add one command. <see cref="AddRectangle"/> adds 5 commands, <see cref="AddCircle"/> 4,
    /// <see cref="AddEllipse"/> 6, <see cref="AddRoundedRectangle"/> 10 (5 when the corners are not rounded),
    /// <see cref="AddPolygon"/> one more than its points (none when there are no points), and <see cref="Append"/> the
    /// commands of the path.
    /// </remarks>
    public PathBuilder(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);

        // The commands past _count are never read: Reserve gives them to be written
        _commands = capacity is 0 ? [] : unsafe(GC.AllocateUninitializedArray<PathCommand>(capacity));
    }

    /// <summary>Gets a value that indicates whether no command was added.</summary>
    public bool IsEmpty => _count is 0 && _fullChunksCount is 0;

    /// <summary>Starts a new contour.</summary>
    /// <param name="x">The x coordinate of the start.</param>
    /// <param name="y">The y coordinate of the start.</param>
    /// <returns>The builder.</returns>
    public PathBuilder MoveTo(double x, double y) => Add(new(PathCommandKind.MoveTo, x, y));

    /// <summary>Draws a straight line.</summary>
    /// <param name="x">The x coordinate of the end.</param>
    /// <param name="y">The y coordinate of the end.</param>
    /// <returns>The builder.</returns>
    public PathBuilder LineTo(double x, double y) => Add(new(PathCommandKind.LineTo, x, y));

    /// <summary>Draws a cubic Bézier curve.</summary>
    /// <param name="x1">The x coordinate of the first control point.</param>
    /// <param name="y1">The y coordinate of the first control point.</param>
    /// <param name="x2">The x coordinate of the second control point.</param>
    /// <param name="y2">The y coordinate of the second control point.</param>
    /// <param name="x">The x coordinate of the end.</param>
    /// <param name="y">The y coordinate of the end.</param>
    /// <returns>The builder.</returns>
    public PathBuilder CubicTo(double x1, double y1, double x2, double y2, double x, double y) => Add(new(PathCommandKind.CubicTo, x, y, x1, y1, x2, y2));

    /// <summary>Draws a quadratic Bézier curve.</summary>
    /// <param name="x1">The x coordinate of the control point.</param>
    /// <param name="y1">The y coordinate of the control point.</param>
    /// <param name="x">The x coordinate of the end.</param>
    /// <param name="y">The y coordinate of the end.</param>
    /// <returns>The builder.</returns>
    public PathBuilder QuadraticTo(double x1, double y1, double x, double y) => Add(new(PathCommandKind.QuadraticTo, x, y, x1, y1));

    /// <summary>Draws an elliptical arc, as the SVG <c>A</c> command.</summary>
    /// <param name="radiusX">The x radius.</param>
    /// <param name="radiusY">The y radius.</param>
    /// <param name="rotation">The rotation of the ellipse, in degrees.</param>
    /// <param name="largeArc">Whether the arc is the larger of the two candidate arcs.</param>
    /// <param name="sweep">Whether the arc is drawn clockwise.</param>
    /// <param name="x">The x coordinate of the end.</param>
    /// <param name="y">The y coordinate of the end.</param>
    /// <returns>The builder.</returns>
    public PathBuilder ArcTo(double radiusX, double radiusY, double rotation, bool largeArc, bool sweep, double x, double y) => Add(new(PathCommandKind.ArcTo, x, y, radiusX, radiusY, rotation, 0, largeArc, sweep));

    /// <summary>Closes the current contour.</summary>
    /// <returns>The builder.</returns>
    public PathBuilder Close() => Add(new(PathCommandKind.Close, 0, 0));

    /// <summary>Adds a circle, as two half arcs, clockwise.</summary>
    /// <param name="centerX">The x coordinate of the center.</param>
    /// <param name="centerY">The y coordinate of the center.</param>
    /// <param name="radius">The radius.</param>
    /// <returns>The builder.</returns>
    public PathBuilder AddCircle(double centerX, double centerY, double radius)
    {
        MoveTo(centerX, centerY - radius);
        ArcTo(radius, radius, 0, largeArc: false, sweep: true, centerX, centerY + radius);
        ArcTo(radius, radius, 0, largeArc: false, sweep: true, centerX, centerY - radius);
        return Close();
    }

    /// <summary>Adds a rectangle, clockwise.</summary>
    /// <param name="x">The left edge.</param>
    /// <param name="y">The top edge.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <returns>The builder.</returns>
    public PathBuilder AddRectangle(double x, double y, double width, double height)
    {
        // The commands are written in place: a barcode is made of thousands of rectangles
        var commands = Reserve(5);
        commands[0] = new(PathCommandKind.MoveTo, x, y);
        commands[1] = new(PathCommandKind.LineTo, x + width, y);
        commands[2] = new(PathCommandKind.LineTo, x + width, y + height);
        commands[3] = new(PathCommandKind.LineTo, x, y + height);
        commands[4] = new(PathCommandKind.Close, 0, 0);
        return this;
    }

    /// <summary>Adds an ellipse, as four cubic Bézier curves, clockwise from its rightmost point.</summary>
    /// <param name="centerX">The x coordinate of the center.</param>
    /// <param name="centerY">The y coordinate of the center.</param>
    /// <param name="radiusX">The x radius.</param>
    /// <param name="radiusY">The y radius.</param>
    /// <returns>The builder.</returns>
    public PathBuilder AddEllipse(double centerX, double centerY, double radiusX, double radiusY)
    {
        var kx = radiusX * Kappa;
        var ky = radiusY * Kappa;
        MoveTo(centerX + radiusX, centerY);
        CubicTo(centerX + radiusX, centerY + ky, centerX + kx, centerY + radiusY, centerX, centerY + radiusY);
        CubicTo(centerX - kx, centerY + radiusY, centerX - radiusX, centerY + ky, centerX - radiusX, centerY);
        CubicTo(centerX - radiusX, centerY - ky, centerX - kx, centerY - radiusY, centerX, centerY - radiusY);
        CubicTo(centerX + kx, centerY - radiusY, centerX + radiusX, centerY - ky, centerX + radiusX, centerY);
        return Close();
    }

    /// <summary>Adds a rectangle with rounded corners, clockwise. The corners are quarters of a circle, as cubic Bézier curves.</summary>
    /// <param name="x">The left edge.</param>
    /// <param name="y">The top edge.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="radius">The radius of the corners, limited to half the smaller side. When it is not positive, the rectangle is the same as <see cref="AddRectangle"/>.</param>
    /// <returns>The builder.</returns>
    public PathBuilder AddRoundedRectangle(double x, double y, double width, double height, double radius)
    {
        radius = Math.Min(radius, Math.Min(width, height) / 2);
        if (!(radius > 0))
            return AddRectangle(x, y, width, height);

        var k = radius * (1 - Kappa);
        MoveTo(x + radius, y);
        LineTo(x + width - radius, y);
        CubicTo(x + width - k, y, x + width, y + k, x + width, y + radius);
        LineTo(x + width, y + height - radius);
        CubicTo(x + width, y + height - k, x + width - k, y + height, x + width - radius, y + height);
        LineTo(x + radius, y + height);
        CubicTo(x + k, y + height, x, y + height - k, x, y + height - radius);
        LineTo(x, y + radius);
        CubicTo(x, y + k, x + k, y, x + radius, y);
        return Close();
    }

    /// <summary>Adds a closed polygon through points, in order. Nothing is added when there are no points.</summary>
    /// <param name="points">The vertices of the polygon.</param>
    /// <returns>The builder.</returns>
    public PathBuilder AddPolygon(params ReadOnlySpan<(double X, double Y)> points)
    {
        if (points.IsEmpty)
            return this;

        MoveTo(points[0].X, points[0].Y);
        foreach (var point in points[1..])
        {
            LineTo(point.X, point.Y);
        }

        return Close();
    }

    /// <summary>Adds the commands of a path, unchanged.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The builder.</returns>
    public PathBuilder Append(PathData path)
    {
        ArgumentNullException.ThrowIfNull(path);
        path.CommandSpan.CopyTo(Reserve(path.CommandSpan.Length));
        return this;
    }

    /// <summary>Creates the path.</summary>
    /// <returns>The path.</returns>
    public PathData Build()
    {
        // The commands fill the only chunk: it is the path. The builder never writes to a full chunk again, it allocates
        // a new one
        if (_fullChunks is null && _count == _commands.Length)
            return new(_commands);

        // Every command of the array is copied: it does not need to be cleared first
        var commands = unsafe(GC.AllocateUninitializedArray<PathCommand>(_fullChunksCount + _count));
        var position = 0;
        if (_fullChunks is not null)
        {
            foreach (var (chunk, count) in _fullChunks)
            {
                chunk.AsSpan(0, count).CopyTo(commands.AsSpan(position));
                position += count;
            }
        }

        _commands.AsSpan(0, _count).CopyTo(commands.AsSpan(position));
        return new(commands);
    }

    private PathBuilder Add(PathCommand command)
    {
        Reserve(1)[0] = command;
        return this;
    }

    /// <summary>Adds <paramref name="count"/> commands, and returns them to be written.</summary>
    private Span<PathCommand> Reserve(int count)
    {
        if (_commands.Length - _count < count)
        {
            Grow(count);
        }

        var start = _count;
        _count = start + count;
        return _commands.AsSpan(start, count);
    }

    private void Grow(int count)
    {
        if (_count > 0)
        {
            (_fullChunks ??= []).Add((_commands, _count));
            _fullChunksCount = checked(_fullChunksCount + _count);
        }

        // The capacity doubles, as the one of a list, until the chunks reach their maximum length. The commands past
        // _count are never read: Reserve gives them to be written
        _commands = unsafe(GC.AllocateUninitializedArray<PathCommand>(Math.Max(count, Math.Clamp(_fullChunksCount, 8, MaxChunkLength))));
        _count = 0;
    }
}
