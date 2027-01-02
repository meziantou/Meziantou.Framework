namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>A figure of a geometry: connected segments.</summary>
internal sealed class XpsFigure(double startX, double startY)
{
    public double StartX { get; } = startX;

    public double StartY { get; } = startY;

    public bool IsClosed { get; set; }

    public bool IsFilled { get; init; } = true;

    public List<XpsSegment> Segments { get; } = [];

    /// <summary>Gets the end of the last segment.</summary>
    public (double X, double Y) Current => Segments.Count is 0 ? (StartX, StartY) : (Segments[^1].X, Segments[^1].Y);

    public void LineTo(double x, double y, bool isStroked = true) => Segments.Add(new XpsSegment(IsCurve: false, 0, 0, 0, 0, x, y, isStroked));

    public void CurveTo(double x1, double y1, double x2, double y2, double x, double y, bool isStroked = true) => Segments.Add(new XpsSegment(IsCurve: true, x1, y1, x2, y2, x, y, isStroked));

    public void QuadraticTo(double controlX, double controlY, double x, double y, bool isStroked = true)
    {
        var (startX, startY) = Current;
        CurveTo(startX + (2 * (controlX - startX) / 3), startY + (2 * (controlY - startY) / 3), x + (2 * (controlX - x) / 3), y + (2 * (controlY - y) / 3), x, y, isStroked);
    }

    /// <summary>Adds an elliptical arc as curves of at most a quarter turn (SVG 2, B.2.4: from the end points to the center).</summary>
    public void ArcTo(double radiusX, double radiusY, double rotation, bool isLargeArc, bool isClockwise, double x, double y, bool isStroked = true)
    {
        var (startX, startY) = Current;
        radiusX = Math.Abs(radiusX);
        radiusY = Math.Abs(radiusY);

        // (The center is not defined when the points are the same, and its computation overflows when they nearly are)
        if (radiusX < 1e-9 || radiusY < 1e-9 || Math.Abs(startX - x) + Math.Abs(startY - y) < 1e-9)
        {
            LineTo(x, y, isStroked);
            return;
        }

        var (sin, cos) = Math.SinCos(rotation * Math.PI / 180);
        var halfX = (startX - x) / 2;
        var halfY = (startY - y) / 2;
        var px = ((cos * halfX) + (sin * halfY)) / radiusX;
        var py = ((cos * halfY) - (sin * halfX)) / radiusY;

        // In the space where the ellipse is a unit circle; an ellipse too small to reach both points is enlarged
        var distance = (px * px) + (py * py);
        if (distance > 1)
        {
            var scale = Math.Sqrt(distance);
            radiusX *= scale;
            radiusY *= scale;
            px /= scale;
            py /= scale;
            distance = 1;
        }

        var factor = distance is 0 ? 0 : Math.Sqrt(Math.Max(0, (1 - distance) / distance)) * (isLargeArc == isClockwise ? -1 : 1);
        var centerX = factor * py;
        var centerY = -factor * px;
        var startAngle = Math.Atan2(py - centerY, px - centerX);
        var sweep = Math.Atan2(-py - centerY, -px - centerX) - startAngle;
        if (isClockwise && sweep < 0)
        {
            sweep += 2 * Math.PI;
        }
        else if (!isClockwise && sweep > 0)
        {
            sweep -= 2 * Math.PI;
        }

        var count = Math.Max(1, (int)Math.Ceiling((Math.Abs(sweep) / (Math.PI / 2)) - 1e-9));
        var step = sweep / count;
        var handle = 4d / 3 * Math.Tan(step / 4);
        var middleX = (startX + x) / 2;
        var middleY = (startY + y) / 2;
        for (var i = 0; i < count; i++)
        {
            var (sin0, cos0) = Math.SinCos(startAngle + (i * step));
            var (sin1, cos1) = Math.SinCos(startAngle + ((i + 1) * step));
            var (x1, y1) = Map(cos0 - (handle * sin0), sin0 + (handle * cos0));
            var (x2, y2) = Map(cos1 + (handle * sin1), sin1 - (handle * cos1));
            var (endX, endY) = i == count - 1 ? (x, y) : Map(cos1, sin1);
            CurveTo(x1, y1, x2, y2, endX, endY, isStroked);
        }

        (double X, double Y) Map(double unitX, double unitY)
        {
            var ellipseX = (unitX + centerX) * radiusX;
            var ellipseY = (unitY + centerY) * radiusY;
            return ((cos * ellipseX) - (sin * ellipseY) + middleX, (sin * ellipseX) + (cos * ellipseY) + middleY);
        }
    }
}
