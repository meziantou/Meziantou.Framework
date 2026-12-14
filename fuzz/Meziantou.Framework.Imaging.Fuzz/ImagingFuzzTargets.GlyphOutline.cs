using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>The difference of the samples of a mask and of the fill of the outline at the moved origin: the coverages of the two may round apart.</summary>
    private const int GlyphOutlineTolerance = 4;

    /// <summary>
    /// <see cref="DrawingCanvas.FillGlyphOutline"/> of a path read from the input: it is rejected when, and only when,
    /// <see cref="VectorPath.Transform(AffineTransform)"/> rejects the transformation; its pixels are those of the fill of the
    /// path transformed with its origin moved to the nearest quarter of a pixel (the nearest pixel without antialiasing),
    /// within a rounding of the coverages, or those of the fill of the path where it is (an outline with an ellipse or an
    /// arc, or too large for a mask); and a mask the cache kept gives the pixels of a mask computed again. The input is a
    /// byte of options (antialiasing), a byte of scale (a power of 2), the four coefficients of the matrix as signed bytes
    /// in 1/16, its offsets as a signed byte and a byte of 1/256, then the elements of the path as
    /// <see cref="PathTransformTarget"/> reads them.
    /// </summary>
    [FuzzTarget("imaging-glyph-outline")]
    [FuzzSeedSource(nameof(GetGlyphOutlineSeeds))]
    [FuzzDictionary(nameof(PathTransformTokens))]
    internal static void GlyphOutlineTarget(ReadOnlySpan<byte> data)
    {
        var isAliased = (FuzzReader.ReadByte(ref data) & 1) != 0;
        var scale = Math.ScaleB(1, (FuzzReader.ReadByte(ref data) % 40) - 8);
        double ReadCoefficient(ref ReadOnlySpan<byte> data) => (sbyte)FuzzReader.ReadByte(ref data) / 16.0 * scale;
        double ReadOffset(ref ReadOnlySpan<byte> data) => (sbyte)FuzzReader.ReadByte(ref data) + (FuzzReader.ReadByte(ref data) / 256.0);
        var m11 = ReadCoefficient(ref data);
        var m12 = ReadCoefficient(ref data);
        var m21 = ReadCoefficient(ref data);
        var m22 = ReadCoefficient(ref data);
        var transform = new AffineTransform(m11, m12, m21, m22, ReadOffset(ref data), ReadOffset(ref data));
        var path = ReadFuzzPath(ref data);
        var brush = new SolidBrush(new Rgba32(250, 120, 10, 190));
        const int Size = 48;

        VectorPath exact;
        try
        {
            exact = path.Transform(transform);
        }
        catch (ArgumentOutOfRangeException)
        {
            try
            {
                Render(canvas => canvas.FillGlyphOutline(brush, path, transform, new GlyphCache(1 << 20)));
            }
            catch (ArgumentOutOfRangeException)
            {
                return;
            }

            FuzzAssert.Fail("A transformation that VectorPath.Transform rejects is drawn");
            return;
        }

        // The origin moved to the nearest quarter of a pixel, or the nearest pixel
        var positions = isAliased ? 1 : 4;
        var snapped = new AffineTransform(m11, m12, m21, m22, Math.Floor((transform.OffsetX * positions) + 0.5) / positions, Math.Floor((transform.OffsetY * positions) + 0.5) / positions);
        var cache = new GlyphCache(1 << 20);
        var masked = Render(canvas => canvas.FillGlyphOutline(brush, path, transform, cache));
        var whereItIs = Render(canvas => canvas.Fill(brush, exact));
        if (!masked.AsSpan().SequenceEqual(whereItIs))
        {
            VectorPath moved;
            try
            {
                moved = path.Transform(snapped);
            }
            catch (ArgumentOutOfRangeException)
            {
                FuzzAssert.Fail("A mask differs from the fill of the outline where it is, and the moved outline is beyond the limit of the canvas");
                return;
            }

            // With antialiasing, the coverage is an area, which a rounding changes a little. Without, a pixel is covered or
            // not by its center: a center on an edge (the sliver of an outline with no area) can turn either way, so only
            // the box of the outline may differ
            var reference = Render(canvas => canvas.Fill(brush, moved));
            var box = moved.Bounds;
            for (var i = 0; i < masked.Length; i++)
            {
                if (isAliased)
                {
                    var (x, y) = (i / 4 % Size, i / 4 / Size);
                    FuzzAssert.True(masked[i] == reference[i] || (x >= box.Left - 1 && x <= box.Right && y >= box.Top - 1 && y <= box.Bottom), $"The sample {i} of the mask differs from the fill of the outline at the moved origin, outside its box: {masked[i]} and {reference[i]}");
                }
                else
                {
                    FuzzAssert.True(Math.Abs(masked[i] - reference[i]) <= GlyphOutlineTolerance, $"The sample {i} of the mask differs from the fill of the outline at the moved origin: {masked[i]} and {reference[i]}");
                }
            }
        }

        // A mask the cache kept gives the same pixels
        FuzzAssert.True(masked.AsSpan().SequenceEqual(Render(canvas => canvas.FillGlyphOutline(brush, path, transform, cache))), "A cached mask gives other pixels");

        byte[] Render(DrawingAction draw)
        {
            using var image = new Image<Rgba32>(Size, Size);
            image.Draw(canvas => canvas.Antialiasing(!isAliased, draw));
            var bytes = new byte[Size * Size * 4];
            image.Frames[0].CopyPixelBytesTo(bytes);
            return bytes;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGlyphOutlineSeeds()
    {
        // The cases of the unit tests: an outline of a line and a curve scaled at a fraction of a pixel, turned a quarter,
        // skewed and mirrored, without antialiasing, an outline too large for a mask, an ellipse, an empty outline, and a
        // transformation beyond the limit of the canvas
        // (the options, the scale byte, 8 for 1, m11, m12, m21, m22 in 1/16, each offset as units and 1/256; then the elements)
        byte[] diamond = [/* move */ 0, 0, 0xFE, /* cubic */ 3, 1, 0xFE, 2, 0xFF, 2, 0, /* lines */ 1, 0, 2, 1, 0xFE, 0, /* close */ 4];
        yield return ("scaled", [0, 11, 0x10, 0, 0, 0x10, 10, 0x4D, 20, 0x9A, .. diamond]);
        yield return ("turned", [0, 11, 0, 0x10, 0xF0, 0, 25, 0x21, 12, 0xE1, .. diamond]);
        yield return ("skewed-mirrored", [0, 11, 0x0D, 0, 0x04, 0xF2, 20, 0x99, 24, 0x5E, .. diamond]);
        yield return ("aliased", [1, 11, 0x10, 0, 0, 0x10, 10, 0x4D, 20, 0x9A, .. diamond]);
        yield return ("too-large", [0, 16, 0x10, 0, 0, 0x10, 2, 0x4D, 2, 0x9A, /* move */ 0, 0, 0, /* lines */ 1, 1, 0, 1, 1, 1, 1, 0, 1, /* close */ 4]);
        yield return ("ellipse", [0, 11, 0x10, 0x04, 0xFE, 0x10, 24, 0x4D, 24, 0x9A, /* ellipse */ 5, 0, 0, 4, 2]);
        yield return ("empty", [0, 11, 0x10, 0, 0, 0x10, 10, 0x4D, 20, 0x9A]);
        yield return ("beyond-limit", [0, 39, 0x10, 0, 0, 0x10, 0, 0, 0, 0, /* move, line */ 0, 0x7F, 0x7F, 1, 0x80, 0x80]);
    }
}
