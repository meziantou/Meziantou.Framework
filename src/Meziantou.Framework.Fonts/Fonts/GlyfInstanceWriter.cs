using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// Writes the glyphs of an instance of a variable font as the static tables of a font with TrueType outlines: the points
/// moved by the <c>gvar</c> table and rounded to font units, the advances of the instance, and the limits that describe them.
/// </summary>
/// <remarks>
/// <para>
/// Every glyph is written as a simple glyph: the offsets of the components of a composite glyph vary, so rounding them
/// and the points of the components separately would move the points twice. The points are written as they are gathered
/// and not from the curves of the outline, whose implied on-curve points would be rounded away from the middle of their
/// neighbors.
/// </para>
/// <para>
/// The glyphs have no instructions: those of the font are for the points of its composite glyphs, and for the control
/// values the <c>cvar</c> table varies. A glyph that is malformed, or that a simple glyph cannot describe, is empty, as
/// it is not drawn when its outline is decoded.
/// </para>
/// <para>
/// The operations of each glyph are charged to its own <see cref="GlyphBudget"/>: a glyph that exceeds it is empty. They
/// are charged to a budget of the whole font too (<see cref="CreateFontBudget"/>), which throws when it is exceeded.
/// </para>
/// </remarks>
internal static class GlyfInstanceWriter
{
    private const int OnCurvePoint = 0x01;
    private const int XShortVector = 0x02;
    private const int YShortVector = 0x04;
    private const int XIsSameOrPositive = 0x10;
    private const int YIsSameOrPositive = 0x20;
    private const int OverlapSimple = 0x40;

    /// <summary>Adds the tables of the glyphs to the tables of a subset, which has the <c>head</c>, <c>hhea</c> and <c>maxp</c> tables of the font.</summary>
    /// <exception cref="FontResourceLimitException">The glyphs exceed <see cref="FontResourceLimits.MaxFontBytes"/>, or the complexity limit of the font.</exception>
    public static void Write(FontFace face, SortedSet<int> glyphs, SortedDictionary<uint, byte[]> tables)
    {
        var limits = face.Data.Limits;
        var fontBudget = CreateFontBudget(face);
        var glyphCount = face.GlyphCount;
        using var glyf = new PooledByteBuffer();
        var loca = new byte[(glyphCount + 1) * 4];
        var hmtx = new byte[glyphCount * 4];
        var limitsOfGlyphs = new GlyphLimits();
        var maxAdvance = 0;
        var minLeftSideBearing = int.MaxValue;
        var minRightSideBearing = int.MaxValue;
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("FontSubsetter"));

        // Only the kept glyphs are visited, in order: the glyphs before a kept glyph, and after the last one, are empty and
        // start where the next kept glyph starts
        var next = 0;
        foreach (var glyph in glyphs)
        {
            if (glyph < 0)
                continue;

            if (glyph >= glyphCount)
                break;

            FontSubsetter.WriteLocations(loca, next, glyph, glyf.Length);
            next = glyph + 1;

            var advance = GetAdvance(face, glyph, ref fontBudget);
            maxAdvance = Math.Max(maxAdvance, advance);
            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(glyph * 4), (ushort)advance);
            if (!TryCollect(face, glyph, scratch, ref fontBudget))
                continue;

            // The most a point takes is a flag and two coordinates of two bytes, with the end of its contour
            var points = scratch.Points;
            var length = glyf.Length + 16L + (7L * points.Length);
            if (length > limits.MaxFontBytes)
                throw new FontResourceLimitException(FontResourceLimitKind.FontBytes, limits.MaxFontBytes, length);

            var box = WriteGlyph(glyf, points, ref limitsOfGlyphs);
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan((glyph * 4) + 2), (short)box.XMin);
            minLeftSideBearing = Math.Min(minLeftSideBearing, box.XMin);
            minRightSideBearing = Math.Min(minRightSideBearing, advance - box.XMax);
        }

        FontSubsetter.WriteLocations(loca, next, glyphCount, glyf.Length);
        tables[FontTags.Glyf] = glyf.Written.ToArray();
        tables[FontTags.Loca] = loca;
        tables[FontTags.Hmtx] = hmtx;

        // xMin, yMin, xMax and yMax; bit 1 of the flags is not changed: no reader needs it, as the bearings are written
        var head = tables[FontTags.Head];
        WriteInt16(head, 36, limitsOfGlyphs.XMin);
        WriteInt16(head, 38, limitsOfGlyphs.YMin);
        WriteInt16(head, 40, limitsOfGlyphs.XMax);
        WriteInt16(head, 42, limitsOfGlyphs.YMax);

        // advanceWidthMax, minLeftSideBearing, minRightSideBearing, xMaxExtent and numberOfHMetrics
        var hhea = tables[FontTags.Hhea];
        if (hhea.Length < 36)
            throw FontErrors.InvalidTable(FontTags.Hhea, "is too short.");

        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(10), (ushort)maxAdvance);
        WriteInt16(hhea, 12, minLeftSideBearing == int.MaxValue ? 0 : minLeftSideBearing);
        WriteInt16(hhea, 14, minRightSideBearing == int.MaxValue ? 0 : minRightSideBearing);
        WriteInt16(hhea, 16, limitsOfGlyphs.XMax);
        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(34), (ushort)glyphCount);

        // maxPoints, maxContours and maxZones (at least 1): there are no composite glyphs and no instructions
        var maxp = tables[FontTags.Maxp];
        if (maxp.Length >= 32)
        {
            maxp.AsSpan(6, 26).Clear();
            BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(6), (ushort)limitsOfGlyphs.MaxPoints);
            BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(8), (ushort)limitsOfGlyphs.MaxContours);
            BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(14), 1);
        }
    }

    /// <summary>
    /// Creates the budget of all the glyphs of a font that are written: the limit of a glyph plus 64 operations per byte
    /// of the font, as <see cref="Type1FontConverter"/>. Without it, every glyph could spend the limit of a glyph.
    /// </summary>
    internal static GlyphBudget CreateFontBudget(FontFace face)
    {
        var limits = face.Data.Limits;

        // Saturated: a limit of long.MaxValue removes the limit, it must not wrap to a negative budget
        var perFile = 64L * face.Data.RawBytes.Length;
        var complexity = limits.MaxGlyphComplexity > long.MaxValue - perFile ? long.MaxValue : limits.MaxGlyphComplexity + perFile;
        return new GlyphBudget(new FontResourceLimits { MaxGlyphComplexity = complexity });
    }

    /// <summary>Gets the advance of a glyph; a glyph whose variations are malformed has none.</summary>
    /// <exception cref="FontResourceLimitException">The font exceeds the budget of the font.</exception>
    internal static int GetAdvance(FontFace face, int glyph, ref GlyphBudget fontBudget)
    {
        var budget = new GlyphBudget(face.Data.Limits);
        int advance;
        try
        {
            advance = Math.Clamp(face.GetAdvanceWidth(glyph, ref budget), 0, ushort.MaxValue);
        }
        catch (FontException)
        {
            advance = 0;
        }

        fontBudget.Charge(budget.Used);
        return advance;
    }

    /// <summary>Gathers the points of a glyph, rounded to font units; <see langword="false"/> when it has none, or when they are not those of a simple glyph.</summary>
    /// <exception cref="FontResourceLimitException">The font exceeds the budget of the font.</exception>
    private static bool TryCollect(FontFace face, int glyph, GlyphScratch scratch, ref GlyphBudget fontBudget)
    {
        var budget = new GlyphBudget(face.Data.Limits);
        try
        {
            face.CollectTrueTypePoints(glyph, scratch, ref budget);
        }
        catch (FontException)
        {
            fontBudget.Charge(budget.Used);
            return false;
        }

        fontBudget.Charge(budget.Used);

        // The coordinates are differences on 16 bits in the file: a glyph larger than that cannot be described
        var points = scratch.Points;
        if (points.Length is 0 or > ushort.MaxValue)
            return false;

        var contours = 0;
        double previousX = 0;
        double previousY = 0;
        foreach (ref var point in points)
        {
            point.X = Math.Round(point.X, MidpointRounding.AwayFromZero);
            point.Y = Math.Round(point.Y, MidpointRounding.AwayFromZero);
            if (!IsInt16(point.X) || !IsInt16(point.Y) || !IsInt16(point.X - previousX) || !IsInt16(point.Y - previousY))
                return false;

            previousX = point.X;
            previousY = point.Y;
            if ((point.Flags & GlyphPoint.EndOfContour) != 0)
            {
                contours++;
            }
        }

        return contours is > 0 and <= short.MaxValue && (points[^1].Flags & GlyphPoint.EndOfContour) != 0;
    }

    // A value that is not a number is not in the range
    private static bool IsInt16(double value) => value is >= short.MinValue and <= short.MaxValue;

    private static (int XMin, int XMax) WriteGlyph(PooledByteBuffer glyf, ReadOnlySpan<GlyphPoint> points, ref GlyphLimits limits)
    {
        var xMin = int.MaxValue;
        var yMin = int.MaxValue;
        var xMax = int.MinValue;
        var yMax = int.MinValue;
        var contours = 0;
        foreach (ref readonly var point in points)
        {
            xMin = Math.Min(xMin, (int)point.X);
            yMin = Math.Min(yMin, (int)point.Y);
            xMax = Math.Max(xMax, (int)point.X);
            yMax = Math.Max(yMax, (int)point.Y);
            contours += (point.Flags & GlyphPoint.EndOfContour) != 0 ? 1 : 0;
        }

        limits.Add(xMin, yMin, xMax, yMax, points.Length, contours);

        // The header, the length of the instructions and the padding take at most 15 bytes; for the points, see Write
        var output = glyf.GetSpan(16 + (7 * points.Length));
        var position = 0;
        AddInt16(output, ref position, contours);
        AddInt16(output, ref position, xMin);
        AddInt16(output, ref position, yMin);
        AddInt16(output, ref position, xMax);
        AddInt16(output, ref position, yMax);
        for (var i = 0; i < points.Length; i++)
        {
            if ((points[i].Flags & GlyphPoint.EndOfContour) != 0)
            {
                AddInt16(output, ref position, i);
            }
        }

        // The length of the instructions
        AddInt16(output, ref position, 0);

        // The contours of variable fonts overlap: a flag of the first point tells the rasterizers that need to know it
        var flags = OverlapSimple;
        var previousX = 0;
        var previousY = 0;
        foreach (ref readonly var point in points)
        {
            flags |= (point.Flags & GlyphPoint.OnCurve) != 0 ? OnCurvePoint : 0;
            flags |= GetFlags((int)point.X - previousX, XShortVector, XIsSameOrPositive);
            flags |= GetFlags((int)point.Y - previousY, YShortVector, YIsSameOrPositive);
            output[position++] = (byte)flags;
            flags = 0;
            previousX = (int)point.X;
            previousY = (int)point.Y;
        }

        previousX = 0;
        foreach (ref readonly var point in points)
        {
            AddDelta(output, ref position, (int)point.X - previousX);
            previousX = (int)point.X;
        }

        previousY = 0;
        foreach (ref readonly var point in points)
        {
            AddDelta(output, ref position, (int)point.Y - previousY);
            previousY = (int)point.Y;
        }

        // Every glyph is padded, so the glyph starts at a multiple of 4
        while (position % 4 != 0)
        {
            output[position++] = 0;
        }

        glyf.Advance(position);
        return (xMin, xMax);
    }

    private static int GetFlags(int delta, int shortVector, int sameOrPositive) => delta switch
    {
        0 => sameOrPositive,
        > 0 and <= 255 => shortVector | sameOrPositive,
        >= -255 and < 0 => shortVector,
        _ => 0,
    };

    private static void AddDelta(Span<byte> output, ref int position, int delta)
    {
        if (delta == 0)
            return;

        if (delta is >= -255 and <= 255)
        {
            output[position++] = (byte)Math.Abs(delta);
        }
        else
        {
            AddInt16(output, ref position, delta);
        }
    }

    private static void AddInt16(Span<byte> output, ref int position, int value)
    {
        output[position++] = (byte)(value >> 8);
        output[position++] = (byte)value;
    }

    private static void WriteInt16(byte[] table, int offset, int value)
        => BinaryPrimitives.WriteInt16BigEndian(table.AsSpan(offset), (short)Math.Clamp(value, short.MinValue, short.MaxValue));

    /// <summary>What the <c>head</c> and <c>maxp</c> tables tell about the glyphs.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct GlyphLimits
    {
        public int XMin { get; private set; }

        public int YMin { get; private set; }

        public int XMax { get; private set; }

        public int YMax { get; private set; }

        public int MaxPoints { get; private set; }

        public int MaxContours { get; private set; }

        public void Add(int xMin, int yMin, int xMax, int yMax, int points, int contours)
        {
            // The first glyph gives the box: every glyph added has a point
            var isFirst = MaxPoints == 0;
            XMin = isFirst ? xMin : Math.Min(XMin, xMin);
            YMin = isFirst ? yMin : Math.Min(YMin, yMin);
            XMax = isFirst ? xMax : Math.Max(XMax, xMax);
            YMax = isFirst ? yMax : Math.Max(YMax, yMax);
            MaxPoints = Math.Max(MaxPoints, points);
            MaxContours = Math.Max(MaxContours, contours);
        }
    }
}
