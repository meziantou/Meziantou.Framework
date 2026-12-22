using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// The glyphs of a buffer by their index, whether its storage has a gap (<see cref="GlyphBuffer.BeginGap"/>) or not:
/// valid until the number of glyphs changes, as a span of them is.
/// </summary>
internal readonly ref struct GlyphSequence
{
    private readonly Span<GlyphInfo> _storage;
    private readonly int _gapStart;
    private readonly int _gapLength;

    public GlyphSequence(Span<GlyphInfo> storage, int gapStart, int gapLength)
    {
        _storage = storage;
        _gapStart = gapStart;
        _gapLength = gapLength;
    }

    /// <summary>Gets the number of glyphs.</summary>
    public int Length => _storage.Length - _gapLength;

    /// <summary>Gets a glyph.</summary>
    public ref GlyphInfo this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index < _gapStart ? index : index + _gapLength];
    }
}
