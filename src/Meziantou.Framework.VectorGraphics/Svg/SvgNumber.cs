using System.Globalization;

namespace Meziantou.Framework.VectorGraphics;

/// <summary>Writes numbers and paths for SVG: invariant culture, a fixed number of decimals, no trailing zeros, no negative zero.</summary>
internal static class SvgNumber
{
    /// <summary>The length of the buffers of <see cref="TryFormat"/>: more than a sign, 15 digits and a decimal point.</summary>
    public const int MaxFastLength = 32;

    private static readonly string[] Formats = [.. Enumerable.Range(0, 16).Select(decimals => decimals is 0 ? "0" : "0." + new string('#', decimals))];

    private static readonly long[] PowersOfTen =
    [
        1, 10, 100, 1_000, 10_000, 100_000, 1_000_000, 10_000_000, 100_000_000, 1_000_000_000, 10_000_000_000, 100_000_000_000,
        1_000_000_000_000, 10_000_000_000_000, 100_000_000_000_000, 1_000_000_000_000_000,
    ];

    public static string Format(double value, int precision)
    {
        Span<char> buffer = stackalloc char[MaxFastLength];
        if (TryFormat(value, precision, buffer, out var written))
            return buffer[..written].ToString();

        return FormatSlow(value, precision);
    }

    /// <summary>
    /// Writes a number as <see cref="Format"/> does, without allocating when it has 15 significant digits at most. Returns
    /// <see langword="false"/> when the number does not fit the destination, which can happen from 16 significant digits.
    /// </summary>
    public static bool TryFormat(double value, int precision, Span<char> destination, out int charsWritten)
    {
        // An integer is its own rounding at any precision, and the product by 10^precision is exact below 1e15: this
        // is the common case of shapes aligned on a grid, such as the modules of a barcode. The other numbers are in a
        // separate method, whose registers the integers do not have to save.
        if ((uint)precision < PowersOfTen.Length && destination.Length >= MaxFastLength && value == Math.Truncate(value) && Math.Abs(value) * PowersOfTen[precision] < 1e15)
            return ((long)value).TryFormat(destination, out charsWritten, provider: CultureInfo.InvariantCulture);

        return TryFormatDecimal(value, precision, destination, out charsWritten);
    }

    private static bool TryFormatDecimal(double value, int precision, Span<char> destination, out int charsWritten)
    {
        if (!double.IsFinite(value) || (uint)precision >= PowersOfTen.Length || destination.Length < MaxFastLength)
            return TryCopy(FormatSlow(value, precision), destination, out charsWritten);

        // The rounding of DecimalRounding.Round, keeping the integer: the value is k / 10^precision
        var first = DecimalRounding.Round(value, precision + 6);
        var scale = (double)PowersOfTen[precision];
        var scaled = first * scale;
        if (!(Math.Abs(scaled) < 1e15))
            return TryCopy(FormatSlow(value, precision), destination, out charsWritten);

        // The custom format writes the 15 significant digits of the double nearest k / 10^precision, which are the digits
        // of k as long as k has 15 digits at most
        var integer = (long)Math.Round(scaled, MidpointRounding.AwayFromZero);
        if (integer is 0)
        {
            destination[0] = '0';
            charsWritten = 1;
            return true;
        }

        var position = 0;
        if (integer < 0)
        {
            destination[position++] = '-';
            integer = -integer;
        }

        var divisor = PowersOfTen[precision];
        var (whole, fraction) = Math.DivRem(integer, divisor);
        _ = whole.TryFormat(destination[position..], out var wholeLength, provider: CultureInfo.InvariantCulture);
        position += wholeLength;
        if (fraction != 0)
        {
            // The decimals, with their leading zeros, without the trailing ones
            var decimals = precision;
            while (fraction % 10 is 0)
            {
                fraction /= 10;
                decimals--;
            }

            destination[position++] = '.';
            for (var i = decimals - 1; i >= 0; i--)
            {
                destination[position + i] = (char)('0' + (fraction % 10));
                fraction /= 10;
            }

            position += decimals;
        }

        charsWritten = position;
        return true;

        static bool TryCopy(string text, Span<char> destination, out int charsWritten)
        {
            if (text.TryCopyTo(destination))
            {
                charsWritten = text.Length;
                return true;
            }

            charsWritten = 0;
            return false;
        }
    }

    /// <summary>Writes a number with the custom format of .NET; <see cref="TryFormat"/> gives the same result faster.</summary>
    internal static string FormatSlow(double value, int precision)
    {
        if (!double.IsFinite(value))
            return "0";

        // The last bits of a computed coordinate can differ between runtimes (fused multiply-add): snap the value to a
        // finer grid first, so the noise cannot move the value across a midpoint
        var rounded = DecimalRounding.Round(DecimalRounding.Round(value, precision + 6), precision);
        if (rounded == 0)
            return "0";

        return rounded.ToString(Formats[precision], CultureInfo.InvariantCulture);
    }

    public static string FormatPath(PathData path, int precision, bool keepVertices = false)
    {
        using var output = new SvgOutput(initialCapacity: 256);
        WritePath(output, path, precision, keepVertices);
        return output.ToString();
    }

    /// <summary>Writes the commands of a path, separated by spaces: the characters never need to be escaped in XML.</summary>
    /// <param name="output">The destination.</param>
    /// <param name="path">The path.</param>
    /// <param name="precision">The number of decimals.</param>
    /// <param name="keepVertices"><see langword="true"/> to write one command for each command, for a path with markers on its vertices.</param>
    public static void WritePath(SvgOutput output, PathData path, int precision, bool keepVertices = false)
    {
        // The offset between the ends of an arc of almost a full turn
        const int OffsetPrecision = 9;

        // A viewer draws nothing for a path that does not start with a move: such a path starts at the origin
        var commands = path.CommandSpan;
        var first = commands.IsEmpty || commands[0].Kind is PathCommandKind.MoveTo;
        if (!first)
        {
            output.Write("M0,0");
        }

        var (x, y) = (0.0, 0.0);
        var (startX, startY) = (0.0, 0.0);
        foreach (ref readonly var command in commands)
        {
            if (!first)
            {
                output.Write(' ');
            }

            first = false;
            switch (command.Kind)
            {
                case PathCommandKind.MoveTo:
                    output.Write('M');
                    WritePoint(output, command.X, command.Y, precision);
                    break;
                case PathCommandKind.LineTo:
                    output.Write('L');
                    WritePoint(output, command.X, command.Y, precision);
                    break;
                case PathCommandKind.CubicTo:
                    output.Write('C');
                    WritePoint(output, command.X1, command.Y1, precision);
                    output.Write(' ');
                    WritePoint(output, command.X2, command.Y2, precision);
                    output.Write(' ');
                    WritePoint(output, command.X, command.Y, precision);
                    break;
                case PathCommandKind.QuadraticTo:
                    output.Write('Q');
                    WritePoint(output, command.X1, command.Y1, precision);
                    output.Write(' ');
                    WritePoint(output, command.X, command.Y, precision);
                    break;
                case PathCommandKind.ArcTo:
                    if (keepVertices && PathData.TryGetOffsetOfAlmostFullArc(x, y, command, out var offsetX, out var offsetY))
                    {
                        // The end is relative to the start, which is rounded: the arc does not move
                        WriteArc(output, command.X1, command.Y1, command.X2, command.LargeArc, command.Sweep, offsetX, offsetY, precision, Math.Max(precision, OffsetPrecision), isRelative: true);
                    }
                    else if (!keepVertices && PathData.TryGetThirdsOfAlmostFullArc(x, y, command, out var firstThird, out var secondThird))
                    {
                        // A viewer skips an arc whose end points are the same once they are rounded, and moves it when they
                        // are close to each other: the ends of the thirds are not
                        WriteArc(output, command.X1, command.Y1, command.X2, largeArc: false, command.Sweep, firstThird.X, firstThird.Y, precision);
                        output.Write(' ');
                        WriteArc(output, command.X1, command.Y1, command.X2, largeArc: false, command.Sweep, secondThird.X, secondThird.Y, precision);
                        output.Write(' ');
                        WriteArc(output, command.X1, command.Y1, command.X2, largeArc: false, command.Sweep, command.X, command.Y, precision);
                    }
                    else
                    {
                        WriteArc(output, command.X1, command.Y1, command.X2, command.LargeArc, command.Sweep, command.X, command.Y, precision);
                    }

                    break;
                case PathCommandKind.Close:
                    output.Write('Z');
                    (x, y) = (startX, startY);
                    continue;
            }

            (x, y) = (command.X, command.Y);
            if (command.Kind is PathCommandKind.MoveTo)
            {
                (startX, startY) = (x, y);
            }
        }
    }

    private static void WriteArc(SvgOutput output, double radiusX, double radiusY, double rotation, bool largeArc, bool sweep, double x, double y, int precision)
        => WriteArc(output, radiusX, radiusY, rotation, largeArc, sweep, x, y, precision, precision, isRelative: false);

    private static void WriteArc(SvgOutput output, double radiusX, double radiusY, double rotation, bool largeArc, bool sweep, double x, double y, int precision, int endPrecision, bool isRelative)
    {
        output.Write(isRelative ? 'a' : 'A');
        WritePoint(output, radiusX, radiusY, precision);
        output.Write(' ');
        Write(output, rotation, precision);
        output.Write(' ');
        output.Write(largeArc ? '1' : '0');
        output.Write(',');
        output.Write(sweep ? '1' : '0');
        output.Write(' ');
        WritePoint(output, x, y, endPrecision);
    }

    /// <summary>
    /// Writes the two factors of a coordinate in a matrix, separated by a space, with 9 significant digits for the largest
    /// one, and at least <paramref name="precision"/> decimals.
    /// </summary>
    public static void WriteFactors(SvgOutput output, double first, double second, int precision)
    {
        const int SignificantDigits = 9;
        var largest = Math.Max(Math.Abs(first), Math.Abs(second));
        var decimals = precision;
        if (largest > 0 && double.IsFinite(largest))
        {
            decimals = Math.Max(precision, SignificantDigits - 1 - (int)Math.Floor(Math.Log10(largest)));
        }

        WriteFactor(first);
        output.Write(' ');
        WriteFactor(second);

        void WriteFactor(double value)
        {
            if (decimals < PowersOfTen.Length)
            {
                Write(output, value, decimals);
            }
            else if (Math.Abs(value) < largest * 1e-9)
            {
                output.Write('0');
            }
            else
            {
                // More decimals than a number can have: the scientific notation
                output.Write(value.ToString("G9", CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>Writes a number as <see cref="Format"/> does.</summary>
    public static void Write(SvgOutput output, double value, int precision)
    {
        if (TryFormat(value, precision, output.GetSpan(MaxFastLength), out var written))
        {
            output.Advance(written);
        }
        else
        {
            output.Write(FormatSlow(value, precision));
        }
    }

    private static void WritePoint(SvgOutput output, double x, double y, int precision)
    {
        Write(output, x, precision);
        output.Write(',');
        Write(output, y, precision);
    }
}
