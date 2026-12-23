using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Css.Fonts;
using Meziantou.Framework.WebPlatform.Unicode;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>A glyph drawn by the math layout: its origin (the left end of its baseline) in CSS px, relative to a reference point, y down.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct MathPlacedGlyph(ushort Glyph, double X, double Y);

/// <summary>
/// The glyphs of a <see cref="MathShapedGlyph"/> with their origins. The repetitions of an extender of a glyph assembly, which may be
/// thousands, are stored once: the memory of a stretched operator does not depend on its size.
/// </summary>
internal sealed class MathPlacedGlyphs
{
    private readonly Run[] _runs;
    private readonly bool _isVertical;
    private readonly double _scale;

    /// <summary>Creates the glyphs of an assembly.</summary>
    /// <param name="runs">The parts of the assembly, in the order of their positions.</param>
    /// <param name="isVertical">Whether the parts are stacked vertically (from the bottom to the top), else from the left to the right.</param>
    /// <param name="scale">The size of a font unit, in CSS px.</param>
    internal MathPlacedGlyphs(Run[] runs, bool isVertical, double scale)
    {
        _runs = runs;
        _isVertical = isVertical;
        _scale = scale;
        foreach (var run in runs)
        {
            Length += run.Count;
        }
    }

    /// <summary>Creates a single glyph at the origin.</summary>
    internal MathPlacedGlyphs(ushort glyph)
        : this([new Run(glyph, 1, 0, 0, 0)], isVertical: false, scale: 1)
    {
    }

    /// <summary>The number of glyphs.</summary>
    public int Length { get; }

    /// <summary>The glyph when there is only one, or null.</summary>
    public ushort? SingleGlyph => Length == 1 ? _runs[0].Glyph : null;

    public Enumerator GetEnumerator() => new(this);

    /// <summary>A part of an assembly: a glyph, its number of repetitions, the position of the first one and the distance between them, and the descent of the glyph (font units).</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Run(ushort Glyph, int Count, double Position, double Step, double Descent);

    /// <summary>Enumerates the glyphs in the order of their positions.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal struct Enumerator
    {
        private readonly MathPlacedGlyphs _glyphs;
        private int _run;
        private int _index;
        private double _position;

        internal Enumerator(MathPlacedGlyphs glyphs)
        {
            _glyphs = glyphs;
            _index = -1;
            _position = glyphs._runs.Length > 0 ? glyphs._runs[0].Position : 0;
        }

        public readonly MathPlacedGlyph Current
        {
            get
            {
                // Vertical: the parts are drawn from the bottom (the alphabetic baseline of the assembly) upwards, the bottom of
                // their bounding box at the position; horizontal: their origins from the left
                var run = _glyphs._runs[_run];
                return _glyphs._isVertical
                    ? new MathPlacedGlyph(run.Glyph, 0, (-_position - run.Descent) * _glyphs._scale)
                    : new MathPlacedGlyph(run.Glyph, _position * _glyphs._scale, 0);
            }
        }

        public bool MoveNext()
        {
            var runs = _glyphs._runs;
            if (_run >= runs.Length)
                return false;

            if (++_index < runs[_run].Count)
            {
                if (_index > 0)
                {
                    _position += runs[_run].Step;
                }

                return true;
            }

            _index = 0;
            if (++_run >= runs.Length)
                return false;

            _position = runs[_run].Position;
            return true;
        }
    }
}

/// <summary>
/// A glyph shaped by the math layout instead of the text layout (a stretched operator, a size variant, a glyph assembly, a
/// radical symbol): the glyphs and their origins relative to the inline-start edge and the alphabetic baseline of the
/// shaped glyph, and its box metrics (https://w3c.github.io/mathml-core/#algorithms-for-glyph-stretching).
/// </summary>
internal sealed record MathShapedGlyph(MatchedFont Font, double EmSize, MathPlacedGlyphs Glyphs, double Width, double Ascent, double Descent, double ItalicCorrection)
{
    /// <summary>The character the glyphs show: the operator, or the radical symbol.</summary>
    public int CodePoint { get; init; }

    /// <summary>Whether the glyph is drawn mirrored around the center of its box (a radical symbol in right-to-left math).</summary>
    public bool IsMirrored { get; init; }
}

/// <summary>A part of a glyph assembly, in font units.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct MathAssemblyPart(ushort Glyph, int StartConnectorLength, int EndConnectorLength, int FullAdvance, bool IsExtender);

/// <summary>The size variants and the assembly of a glyph in a direction: the ones of the MATH table, or a Unicode-based assembly.</summary>
internal sealed record MathConstruction(IReadOnlyList<MathGlyphVariant> Variants, MathAssemblyPart[] Parts, int ItalicsCorrection, int MinConnectorOverlap);

/// <summary>
/// The glyphs of the math layout (https://w3c.github.io/mathml-core/#size-variants-for-operators-mathvariants): the size variants
/// and the glyph assemblies of the MathVariants table of the OpenType MATH table.
/// </summary>
internal static class MathStretchyGlyphs
{
    /// <summary>The maximum number of repetitions of the extenders of an assembly (an extender may be tiny compared with the target size).</summary>
    private const int MaxRepetitions = 4096;

    /// <summary>
    /// The maximum number of glyphs of an assembly whose extenders are repeated more than once: a font may give an assembly
    /// thousands of extenders, each repeated up to <see cref="MaxRepetitions"/> times.
    /// </summary>
    internal const int MaxAssemblyGlyphs = 16384;

    /// <summary>
    /// "Get a glyph corresponding to a character c given a directionality dir" (https://w3c.github.io/mathml-core/#dfn-get-a-glyph-corresponding-to-a-character):
    /// the glyph of the first available font; in rtl, its <c>rtlm</c> variant (the single substitutions of the feature), else the
    /// glyph of the Bidi_Mirroring_Glyph of a Bidi_Mirrored character (a failure when it has none).
    /// </summary>
    public static bool TryGetGlyph(MatchedFont font, double emSize, int codePoint, bool rightToLeft, out ushort glyph)
    {
        glyph = font.GetGlyph(codePoint);
        if (glyph == 0)
            return false;

        if (rightToLeft)
        {
            var mirrored = font.Font.GetMathSubstitution(glyph, OpenTypeTag.RightToLeftMirroredForms, instance: font.GetVariationInstance(emSize));
            if (mirrored != glyph)
            {
                glyph = mirrored;
                return true;
            }

            if (UnicodeProperties.IsBidiMirrored(codePoint))
            {
                var mirroredCodePoint = CharacterProperties.GetBidiMirroringGlyph(codePoint);
                glyph = mirroredCodePoint >= 0 ? font.GetGlyph(mirroredCodePoint) : (ushort)0;
                return glyph != 0;
            }
        }

        return true;
    }

    /// <summary>Returns the advance width and the ink ascent and descent (from the bounding box) of a glyph, in font units.</summary>
    private static (double Advance, double Ascent, double Descent) GetGlyphMetrics(OpenTypeFont font, ushort glyph)
    {
        var advance = font.GetAdvanceWidth(glyph);
        return font.TryGetGlyphBounds(glyph, out var bounds) ? (advance, bounds.YMax, -bounds.YMin) : (advance, 0, 0);
    }

    /// <summary>Shapes one glyph without stretching ("normal shaping and bounding box for that glyph").</summary>
    public static MathShapedGlyph ShapeGlyph(MatchedFont font, double emSize, ushort glyph)
    {
        var scale = emSize / font.Font.UnitsPerEm;
        var (advance, ascent, descent) = GetGlyphMetrics(font.Font, glyph);
        var italicCorrection = font.Font.MathTable?.GetItalicsCorrection(glyph) ?? 0;
        return new MathShapedGlyph(font, emSize, new MathPlacedGlyphs(glyph), advance * scale, ascent * scale, descent * scale, italicCorrection * scale);
    }

    /// <summary>
    /// "The preferred inline size of a glyph stretched along the block axis" (https://w3c.github.io/mathml-core/#dfn-preferred-inline-size-of-a-glyph-stretched-along-the-block-axis):
    /// the largest advance width of the glyph, of its vertical size variants and of its vertical assembly, in CSS px.
    /// </summary>
    public static double GetPreferredInlineSize(MatchedFont font, double emSize, ushort glyph, int codePoint)
    {
        var openType = font.Font;
        double size = openType.GetAdvanceWidth(glyph);
        if (GetConstruction(font, glyph, codePoint, vertical: true) is { } construction)
        {
            foreach (var variant in construction.Variants)
            {
                size = Math.Max(size, openType.GetAdvanceWidth((ushort)variant.Glyph));
            }

            if (IsValidAssembly(construction))
            {
                foreach (var part in construction.Parts)
                {
                    size = Math.Max(size, openType.GetAdvanceWidth(part.Glyph));
                }
            }
        }

        return size * emSize / openType.UnitsPerEm;
    }

    /// <summary>Whether the font has a construction to stretch the glyph in a direction.</summary>
    public static bool CanStretch(MatchedFont font, ushort glyph, int codePoint, bool vertical) => GetConstruction(font, glyph, codePoint, vertical) is not null;

    /// <summary>
    /// Returns the construction of a glyph in a direction: the one of the MATH table, or the Unicode-based assembly of its
    /// character when the font has no MathVariants table (https://w3c.github.io/mathml-core/#unicode-based-glyph-assemblies).
    /// </summary>
    internal static MathConstruction? GetConstruction(MatchedFont font, ushort glyph, int codePoint, bool vertical)
    {
        if (font.Font.MathTable is not { HasVariants: true } math)
            return MathUnicodeAssemblies.GetConstruction(font, codePoint, vertical);

        if (math.GetConstruction(glyph, vertical) is not { } construction)
            return null;

        var parts = new MathAssemblyPart[construction.AssemblyParts.Count];
        for (var i = 0; i < parts.Length; i++)
        {
            var part = construction.AssemblyParts[i];
            parts[i] = new MathAssemblyPart((ushort)part.Glyph, part.StartConnectorLength, part.EndConnectorLength, part.FullAdvance, part.IsExtender);
        }

        return new MathConstruction(construction.Variants, parts, construction.AssemblyItalicsCorrection, math.MinConnectorOverlap);
    }

    /// <summary>Returns a glyph made of a single glyph with the form that a feature of the font substitutes for it, or the glyph itself.</summary>
    public static MathShapedGlyph Substitute(MathShapedGlyph shaped, uint feature)
    {
        if (shaped.Glyphs.SingleGlyph is not { } glyph)
            return shaped;

        var substitute = shaped.Font.Font.GetMathSubstitution(glyph, feature, instance: shaped.Font.GetVariationInstance(shaped.EmSize));
        return substitute == glyph ? shaped : ShapeGlyph(shaped.Font, shaped.EmSize, substitute);
    }

    /// <summary>
    /// "The algorithm to shape a stretchy glyph to inline (respectively block) dimension T" (https://w3c.github.io/mathml-core/#dfn-shape-a-stretchy-glyph):
    /// the glyph itself, a size variant or a glyph assembly; null when the font has no construction for the glyph in that direction.
    /// </summary>
    /// <param name="font">The first available font.</param>
    /// <param name="emSize">The used em size of the font.</param>
    /// <param name="glyph">The glyph.</param>
    /// <param name="codePoint">The character of the glyph.</param>
    /// <param name="vertical">Whether the glyph is stretched along the block axis (vertically).</param>
    /// <param name="target">The target size T, in CSS px.</param>
    public static MathShapedGlyph? Shape(MatchedFont font, double emSize, ushort glyph, int codePoint, bool vertical, double target)
    {
        var openType = font.Font;
        if (GetConstruction(font, glyph, codePoint, vertical) is not { } construction)
            return null;

        var scale = emSize / openType.UnitsPerEm;
        var targetUnits = target / scale;

        // The glyph itself, then the size variants
        var (advance, ascent, descent) = GetGlyphMetrics(openType, glyph);
        if ((vertical ? ascent + descent : advance) >= targetUnits)
            return ShapeGlyph(font, emSize, glyph);

        var lastTried = glyph;
        foreach (var variant in construction.Variants)
        {
            lastTried = (ushort)variant.Glyph;
            if (variant.AdvanceMeasurement >= targetUnits)
                return ShapeGlyph(font, emSize, (ushort)variant.Glyph);
        }

        if (!IsValidAssembly(construction))
            return ShapeGlyph(font, emSize, lastTried);

        return ShapeAssembly(font, emSize, construction, targetUnits, vertical);
    }

    /// <summary>
    /// https://w3c.github.io/mathml-core/#the-glyphassembly-table: the assembly is valid when it has extenders and when the extenders
    /// make it grow. The connectors shorter than the minimum overlap do not invalidate it (as in the browsers: WPT
    /// mathml/presentation-markup/operators/mo-minsize-maxsize-001.html uses a part without start connector): they limit the overlap.
    /// </summary>
    private static bool IsValidAssembly(MathConstruction construction)
    {
        var parts = construction.Parts;
        if (parts.Length == 0)
            return false;

        var extenderCount = 0;
        var extenderSize = 0;
        foreach (var part in parts)
        {
            if (part.IsExtender)
            {
                extenderCount++;
                extenderSize += part.FullAdvance;
            }
        }

        return extenderCount > 0 && extenderSize - (construction.MinConnectorOverlap * extenderCount) > 0;
    }

    /// <summary>Builds the glyph assembly of a target size (font units): the extenders repeated r_min times with the overlap o_max.</summary>
    internal static MathShapedGlyph ShapeAssembly(MatchedFont font, double emSize, MathConstruction construction, double target, bool vertical)
    {
        var openType = font.Font;
        var parts = construction.Parts;
        var minOverlap = construction.MinConnectorOverlap;
        var extenderCount = 0;
        var nonExtenderCount = 0;
        double extenderSize = 0;
        double nonExtenderSize = 0;
        foreach (var part in parts)
        {
            if (part.IsExtender)
            {
                extenderCount++;
                extenderSize += part.FullAdvance;
            }
            else
            {
                nonExtenderCount++;
                nonExtenderSize += part.FullAdvance;
            }
        }

        var extenderNonOverlapping = extenderSize - (minOverlap * extenderCount);
        var repetitions = (int)Math.Clamp(Math.Ceiling((target - nonExtenderSize + (minOverlap * (nonExtenderCount - 1))) / extenderNonOverlapping), 0, MaxRepetitions);
        repetitions = Math.Min(repetitions, Math.Max(1, (MaxAssemblyGlyphs - nonExtenderCount) / extenderCount));
        var glyphCount = nonExtenderCount + (repetitions * extenderCount);
        double overlap = 0;
        if (glyphCount > 1)
        {
            // o_max: the theoretical overlap, limited by the connectors that join two glyphs (the start connector of the first part
            // and the end connector of the last part join nothing, unless they are repeated extenders)
            overlap = ((nonExtenderSize + (repetitions * extenderSize)) - target) / (glyphCount - 1);
            for (var i = 0; i < parts.Length; i++)
            {
                if (i != 0 || parts[i].IsExtender)
                {
                    overlap = Math.Min(overlap, parts[i].StartConnectorLength);
                }

                if (i != parts.Length - 1 || parts[i].IsExtender)
                {
                    overlap = Math.Min(overlap, parts[i].EndConnectorLength);
                }
            }

            overlap = Math.Max(0, overlap);
        }

        var size = nonExtenderSize + (repetitions * extenderSize) - (overlap * (glyphCount - 1));
        var scale = emSize / openType.UnitsPerEm;
        var runs = new List<MathPlacedGlyphs.Run>(parts.Length);
        double position = 0;
        double maxWidth = 0;
        double maxAscent = 0;
        double maxDescent = 0;
        foreach (var part in parts)
        {
            var (advance, ascent, descent) = GetGlyphMetrics(openType, part.Glyph);
            maxWidth = Math.Max(maxWidth, advance);
            maxAscent = Math.Max(maxAscent, ascent);
            maxDescent = Math.Max(maxDescent, descent);
            var count = part.IsExtender ? repetitions : 1;
            if (count == 0)
                continue;

            var step = part.FullAdvance - overlap;
            runs.Add(new MathPlacedGlyphs.Run(part.Glyph, count, position, step, descent));
            for (var r = 0; r < count; r++)
            {
                position += step;
            }
        }

        var glyphs = new MathPlacedGlyphs([.. runs], vertical, scale);
        var italicCorrection = construction.ItalicsCorrection * scale;
        return vertical
            ? new MathShapedGlyph(font, emSize, glyphs, maxWidth * scale, size * scale, 0, italicCorrection)
            : new MathShapedGlyph(font, emSize, glyphs, size * scale, maxAscent * scale, maxDescent * scale, italicCorrection);
    }
}
