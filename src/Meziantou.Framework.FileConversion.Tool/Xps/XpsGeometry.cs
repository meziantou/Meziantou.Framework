using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>The geometry of a path or of a clip: figures of lines and curves.</summary>
internal sealed class XpsGeometry
{
    public List<XpsFigure> Figures { get; } = [];

    public PdfFillRule FillRule { get; set; } = PdfFillRule.EvenOdd;

    /// <summary>Gets a value indicating whether every figure is filled and every segment is stroked, so that one path does both.</summary>
    public bool IsUniform => Figures.TrueForAll(figure => figure.IsFilled && figure.Segments.TrueForAll(segment => segment.IsStroked));

    /// <summary>
    /// Parses the abbreviated syntax of a geometry (<c>F1 M 0,0 L 10,0 Z</c>; XPS specification, "Abbreviated Geometry Syntax").
    /// The figures before an error are kept.
    /// </summary>
    public static XpsGeometry Parse(string data)
    {
        var result = new XpsGeometry();
        var reader = new NumberReader(data);
        XpsFigure? figure = null;
        (double X, double Y) current = (0, 0);
        (double X, double Y)? control = null;
        if (reader.TryReadCommand(out var first))
        {
            if (first is 'F')
            {
                if (!reader.TryReadNumber(out var rule))
                    return result;

                result.FillRule = rule is 1 ? PdfFillRule.NonZero : PdfFillRule.EvenOdd;
            }
            else
            {
                reader.Unread();
            }
        }

        Span<double> n = stackalloc double[7];
        while (reader.TryReadCommand(out var command))
        {
            var isRelative = char.IsAsciiLetterLower(command);
            var upper = char.ToUpperInvariant(command);
            if (upper is 'Z')
            {
                if (figure is not null)
                {
                    figure.IsClosed = true;
                    current = (figure.StartX, figure.StartY);
                    figure = null;
                }

                control = null;
                continue;
            }

            var count = upper switch
            {
                'M' or 'L' => 2,
                'H' or 'V' => 1,
                'C' => 6,
                'Q' or 'S' => 4,
                'A' => 7,
                _ => 0,
            };
            if (count is 0)
                return result;

            var isFirst = true;
            while (reader.TryReadNumbers(n[..count], isArc: upper is 'A'))
            {
                var (baseX, baseY) = isRelative ? current : (0, 0);
                if (upper is 'M' && isFirst)
                {
                    current = (baseX + n[0], baseY + n[1]);
                    figure = new XpsFigure(current.X, current.Y);
                    result.Figures.Add(figure);
                    isFirst = false;
                    control = null;
                    continue;
                }

                isFirst = false;
                if (figure is null)
                {
                    // After Z, a figure starts where the previous one started
                    figure = new XpsFigure(current.X, current.Y);
                    result.Figures.Add(figure);
                }

                (double X, double Y)? nextControl = null;
                switch (upper)
                {
                    case 'M' or 'L':
                        figure.LineTo(baseX + n[0], baseY + n[1]);
                        break;
                    case 'H':
                        figure.LineTo(baseX + n[0], current.Y);
                        break;
                    case 'V':
                        figure.LineTo(current.X, baseY + n[0]);
                        break;
                    case 'C':
                        nextControl = (baseX + n[2], baseY + n[3]);
                        figure.CurveTo(baseX + n[0], baseY + n[1], baseX + n[2], baseY + n[3], baseX + n[4], baseY + n[5]);
                        break;
                    case 'S':
                        // The first control point is the reflection of the last one of the previous curve
                        (double X, double Y) reflected = control is { } previous ? ((2 * current.X) - previous.X, (2 * current.Y) - previous.Y) : current;
                        nextControl = (baseX + n[0], baseY + n[1]);
                        figure.CurveTo(reflected.X, reflected.Y, baseX + n[0], baseY + n[1], baseX + n[2], baseY + n[3]);
                        break;
                    case 'Q':
                        figure.QuadraticTo(baseX + n[0], baseY + n[1], baseX + n[2], baseY + n[3]);
                        break;
                    case 'A':
                        figure.ArcTo(n[0], n[1], n[2], n[3] is not 0, n[4] is not 0, baseX + n[5], baseY + n[6]);
                        break;
                }

                control = nextControl;
                current = figure.Current;
            }

            if (isFirst)
                return result;
        }

        return result;
    }

    /// <summary>Gets a copy whose points are transformed.</summary>
    public XpsGeometry Transform(PdfMatrix matrix)
    {
        if (matrix == PdfMatrix.Identity)
            return this;

        var result = new XpsGeometry { FillRule = FillRule };
        foreach (var figure in Figures)
        {
            var (startX, startY) = matrix.Transform(figure.StartX, figure.StartY);
            var copy = new XpsFigure(startX, startY) { IsClosed = figure.IsClosed, IsFilled = figure.IsFilled };
            foreach (var segment in figure.Segments)
            {
                var (x1, y1) = matrix.Transform(segment.X1, segment.Y1);
                var (x2, y2) = matrix.Transform(segment.X2, segment.Y2);
                var (x, y) = matrix.Transform(segment.X, segment.Y);
                copy.Segments.Add(segment with { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, X = x, Y = y });
            }

            result.Figures.Add(copy);
        }

        return result;
    }

    /// <summary>Gets a rectangle that contains the geometry: the one of its points and of its control points, or null when it is empty.</summary>
    public XpsRect? GetBounds()
    {
        XpsRect? result = null;
        foreach (var figure in Figures)
        {
            Add(figure.StartX, figure.StartY);
            foreach (var segment in figure.Segments)
            {
                if (segment.IsCurve)
                {
                    Add(segment.X1, segment.Y1);
                    Add(segment.X2, segment.Y2);
                }

                Add(segment.X, segment.Y);
            }
        }

        return result;

        void Add(double x, double y)
        {
            var point = new XpsRect(x, y, x, y);
            result = result?.Union(point) ?? point;
        }
    }

    /// <summary>Gets a value indicating whether the geometry is one rectangle whose sides are parallel to the axes.</summary>
    public bool IsRectangle()
    {
        if (Figures is not [{ IsFilled: true } figure] || figure.Segments.Count is not (3 or 4) || figure.Segments.Exists(segment => segment.IsCurve))
            return false;

        if (figure.Segments.Count is 4 && (figure.Segments[3].X != figure.StartX || figure.Segments[3].Y != figure.StartY))
            return false;

        var (a, b, c) = (figure.Segments[0], figure.Segments[1], figure.Segments[2]);
        return (figure.StartY == a.Y && a.X == b.X && b.Y == c.Y && c.X == figure.StartX)
            || (figure.StartX == a.X && a.Y == b.Y && b.X == c.X && c.Y == figure.StartY);
    }

    /// <summary>Adds the filled figures to the current path of a content stream.</summary>
    /// <returns><see langword="false"/> when there is no figure.</returns>
    public bool AppendFill(PdfContentBuilder builder)
    {
        var hasFigure = false;
        foreach (var figure in Figures)
        {
            if (!figure.IsFilled)
                continue;

            hasFigure = true;
            builder.MoveTo(figure.StartX, figure.StartY);
            foreach (var segment in figure.Segments)
            {
                Append(builder, segment);
            }

            // Open figures are filled as if they were closed: only the stroke of a figure that is painted with its fill differs
            if (figure.IsClosed)
            {
                builder.ClosePath();
            }
        }

        return hasFigure;
    }

    /// <summary>Adds the stroked segments to the current path of a content stream.</summary>
    /// <returns><see langword="false"/> when there is no segment.</returns>
    public bool AppendStroke(PdfContentBuilder builder)
    {
        var hasSegment = false;
        foreach (var figure in Figures)
        {
            var current = (X: figure.StartX, Y: figure.StartY);
            var isOpen = false;
            foreach (var segment in figure.Segments)
            {
                if (segment.IsStroked)
                {
                    if (!isOpen)
                    {
                        builder.MoveTo(current.X, current.Y);
                        isOpen = true;
                    }

                    Append(builder, segment);
                    hasSegment = true;
                }
                else
                {
                    isOpen = false;
                }

                current = (segment.X, segment.Y);
            }

            if (!figure.IsClosed || figure.Segments.Count is 0)
                continue;

            if (figure.Segments.TrueForAll(segment => segment.IsStroked))
            {
                builder.ClosePath();
            }
            else
            {
                // The line that closes the figure, when a segment is not stroked: closing the path would go to the last MoveTo
                if (!isOpen)
                {
                    builder.MoveTo(current.X, current.Y);
                }

                builder.LineTo(figure.StartX, figure.StartY);
                hasSegment = true;
            }
        }

        return hasSegment;
    }

    private static void Append(PdfContentBuilder builder, XpsSegment segment)
    {
        if (segment.IsCurve)
        {
            builder.CurveTo(segment.X1, segment.Y1, segment.X2, segment.Y2, segment.X, segment.Y);
        }
        else
        {
            builder.LineTo(segment.X, segment.Y);
        }
    }

    /// <summary>Reads the commands and the numbers of a geometry: a separator is not needed before a sign, or after a command.</summary>
    private ref struct NumberReader(ReadOnlySpan<char> data)
    {
        private readonly ReadOnlySpan<char> _data = data;
        private int _position;

        public bool TryReadCommand(out char command)
        {
            SkipSeparators();
            if (_position < _data.Length && char.IsAsciiLetter(_data[_position]))
            {
                command = _data[_position++];
                return true;
            }

            command = default;
            return false;
        }

        public void Unread() => _position--;

        public bool TryReadNumbers(scoped Span<double> numbers, bool isArc)
        {
            for (var i = 0; i < numbers.Length; i++)
            {
                // The flags of an arc are one digit, which the next number can follow without a separator
                if (isArc && i is 3 or 4)
                {
                    SkipSeparators();
                    if (_position < _data.Length && _data[_position] is '0' or '1')
                    {
                        numbers[i] = _data[_position++] - '0';
                        continue;
                    }

                    return false;
                }

                if (!TryReadNumber(out numbers[i]))
                    return false;
            }

            return true;
        }

        public bool TryReadNumber(out double number)
        {
            SkipSeparators();
            var start = _position;
            var end = start;
            var hasPoint = false;
            var hasExponent = false;
            for (; end < _data.Length; end++)
            {
                var c = _data[end];
                if (char.IsAsciiDigit(c))
                    continue;

                if (c is '.' && !hasPoint && !hasExponent)
                {
                    hasPoint = true;
                }
                else if (c is 'e' or 'E' && !hasExponent && end > start)
                {
                    hasExponent = true;
                }
                else if (c is not ('-' or '+') || (end > start && _data[end - 1] is not ('e' or 'E')))
                {
                    break;
                }
            }

            if (XpsValues.ParseNumber(_data[start..end]) is not { } value)
            {
                number = 0;
                return false;
            }

            _position = end;
            number = value;
            return true;
        }

        private void SkipSeparators()
        {
            while (_position < _data.Length && _data[_position] is ' ' or ',' or '\t' or '\r' or '\n')
            {
                _position++;
            }
        }
    }
}
