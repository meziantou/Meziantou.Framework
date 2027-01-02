namespace Meziantou.Framework.Fonts;

/// <summary>Reads the <c>sbix</c> table: glyphs as images, in strikes made for a number of pixels per em.</summary>
/// <remarks>
/// OpenType specification, "sbix - Standard Bitmap Graphics Table". A strike has, for each glyph, an image in a
/// standard format (PNG, JPEG or TIFF) and the position of its lower left corner from the origin of the glyph. A glyph
/// can refer to the image of another glyph. The color emoji font of macOS also has the type <c>flip</c>, which the
/// specification does not have: the mirror image of another glyph (a person who faces right).
/// </remarks>
internal sealed class SbixTable
{
    private const uint Png = ((uint)'p' << 24) | ((uint)'n' << 16) | ((uint)'g' << 8) | ' ';
    private const uint Jpeg = ((uint)'j' << 24) | ((uint)'p' << 16) | ((uint)'g' << 8) | ' ';
    private const uint Tiff = ((uint)'t' << 24) | ((uint)'i' << 16) | ((uint)'f' << 8) | 'f';
    private const uint PngHeader = ((uint)'I' << 24) | ((uint)'H' << 16) | ((uint)'D' << 8) | 'R';
    private const uint Mirrored = ((uint)'f' << 24) | ((uint)'l' << 16) | ((uint)'i' << 8) | 'p';
    private const uint Duplicate = ((uint)'d' << 24) | ((uint)'u' << 16) | ((uint)'p' << 8) | 'e';

    private readonly int _strikeCount;
    private readonly int _glyphCount;

    private SbixTable(int strikeCount, int glyphCount)
    {
        _strikeCount = strikeCount;
        _glyphCount = glyphCount;
    }

    /// <summary>Reads the header of the table, or returns <see langword="null"/> when it has no strike or a version that is not known.</summary>
    public static SbixTable? Read(ReadOnlySpan<byte> table, int glyphCount)
    {
        if (table.Length < 8 || FontBinary.UInt16(table, 0) != 1)
            return null;

        var strikeCount = FontBinary.UInt32(table, 4);
        if (strikeCount == 0 || strikeCount > (table.Length - 8) / 4)
            return null;

        return new SbixTable((int)strikeCount, glyphCount);
    }

    /// <summary>Finds the image of a glyph in the strike that suits a size.</summary>
    /// <param name="table">The table.</param>
    /// <param name="tableOffset">The position of the table in the bytes of the font.</param>
    /// <param name="glyphId">The glyph.</param>
    /// <param name="size">The size the glyph is drawn at, in pixels per em.</param>
    /// <param name="glyph">The image.</param>
    /// <param name="budget">The budget of the lookup: each strike costs one operation.</param>
    /// <returns><see langword="false"/> when the strike has no image for the glyph, or an image of a type the specification does not have.</returns>
    public bool TryGetGlyph(ReadOnlySpan<byte> table, int tableOffset, int glyphId, double size, out BitmapGlyph glyph, ref GlyphBudget budget)
    {
        glyph = default;
        if ((uint)glyphId >= (uint)_glyphCount)
            return false;

        budget.Charge(_strikeCount);

        // The smallest strike that is at least as large as the size: it is scaled down. Else the largest one. A strike
        // can lack images that the others have: the strikes that have the glyph come first.
        var strike = 0;
        var strikeSize = 0;
        var strikeHasGlyph = false;
        for (var i = 0; i < _strikeCount; i++)
        {
            var offset = FontBinary.Offset32(table, 8 + (i * 4));
            var pixelsPerEm = FontBinary.UInt16(table, offset);
            var hasGlyph = HasGlyph(table, offset, glyphId);
            if (strikeHasGlyph && !hasGlyph)
                continue;

            if (strike == 0 || (hasGlyph && !strikeHasGlyph) || (strikeSize < size ? pixelsPerEm > strikeSize : pixelsPerEm >= size && pixelsPerEm < strikeSize))
            {
                strike = offset;
                strikeSize = pixelsPerEm;
                strikeHasGlyph = hasGlyph;
            }
        }

        if (strikeSize == 0)
            return false;

        // A glyph can stand for the image of another glyph, or for its mirror image, which can do the same: a few steps
        // are followed.
        var isMirrored = false;
        for (var step = 0; step < 8; step++)
        {
            var start = FontBinary.UInt32(table, strike + 4 + (glyphId * 4));
            var end = FontBinary.UInt32(table, strike + 8 + (glyphId * 4));
            if (end < start || end - start < 8)
                return false;

            var data = FontBinary.Slice(table, (long)strike + start, end - start);
            var type = FontBinary.UInt32(data, 4);
            if (type is Duplicate or Mirrored)
            {
                if (data.Length < 10)
                    return false;

                glyphId = FontBinary.UInt16(data, 8);
                if ((uint)glyphId >= (uint)_glyphCount)
                    return false;

                isMirrored ^= type == Mirrored;
                continue;
            }

            // The three types of the specification. Another type (the PDF and mask data of older fonts) is no image.
            BitmapGlyphFormat format;
            switch (type)
            {
                case Png:
                    format = BitmapGlyphFormat.Png;
                    break;

                case Jpeg:
                    format = BitmapGlyphFormat.Jpeg;
                    break;

                case Tiff:
                    format = BitmapGlyphFormat.Tiff;
                    break;

                default:
                    return false;
            }

            var left = FontBinary.Int16(data, 0);
            var bottom = FontBinary.Int16(data, 2);
            // The size of a PNG image is in its header (PNG specification, "IHDR Image header"); the other formats
            // give it to their decoder only.
            var image = data[8..];
            var width = 0;
            var height = 0;
            if (format == BitmapGlyphFormat.Png && image.Length >= 24 && FontBinary.UInt32(image, 12) == PngHeader)
            {
                width = (int)Math.Min(FontBinary.UInt32(image, 16), int.MaxValue);
                height = (int)Math.Min(FontBinary.UInt32(image, 20), int.MaxValue);
            }

            glyph = new BitmapGlyph(tableOffset + strike + (int)start + 8, data.Length - 8, strikeSize, strikeSize, left, bottom, 0, format)
            {
                Width = width,
                Height = height,
                BitDepth = 32,
                GlyphId = glyphId,
                IsMirrored = isMirrored,
            };
            return true;
        }

        return false;
    }

    /// <summary>Tells whether a strike has data for a glyph. A strike that is cut has none: reading it is an error only when no other strike has the glyph.</summary>
    private static bool HasGlyph(ReadOnlySpan<byte> table, int strike, int glyphId)
    {
        var position = (long)strike + 4 + (glyphId * 4L);
        if (position + 8 > table.Length)
            return false;

        var start = FontBinary.UInt32(table, (int)position);
        var end = FontBinary.UInt32(table, (int)position + 4);
        return end >= start && end - start >= 8;
    }
}
