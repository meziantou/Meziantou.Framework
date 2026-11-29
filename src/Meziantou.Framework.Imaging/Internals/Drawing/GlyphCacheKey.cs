using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// What a glyph computes from: the coverage of an outline (the linear part of the transformation from font units to
/// pixels, the position of the origin in its pixel in quarters, antialiasing and synthetic bold), or the display list of a
/// glyph a font draws with its own colors (its palette, and the size of a bitmap). The outline of a glyph of a hinted
/// layout is the one its hinting gives. The outline of <see cref="DrawingCanvas.FillGlyphOutline"/> is a path, found by
/// its reference: <see cref="Face"/> is then <see langword="null"/>.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct GlyphCacheKey(FontFace? Face, int Glyph, bool IsColor, double Size, int Palette, double A, double B, double C, double D, int FractionX, int FractionY, bool IsAliased, double BoldWidth, TextHinting Hinting = TextHinting.None, VectorPath? Outline = null);
