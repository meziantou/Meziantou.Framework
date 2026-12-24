using Meziantou.Framework.Imaging.Drawing;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// What the pixels of the result of a primitive depend on, beyond the reach of the primitives from what is drawn: what
/// says whether a <see cref="FilterGraph"/> can be computed around the drawing only. A value is worth the ones before it.
/// </summary>
internal enum FilterLocality : byte
{
    /// <summary>A pixel may have a color anywhere, and depend on pixels far from it.</summary>
    Everywhere,

    /// <summary>A pixel may have a color anywhere, which depends on its place and on the same pixel of the inputs only: a flood.</summary>
    Pointwise,

    /// <summary>The pixels are transparent, but for what the running sums of a blur leave (a few units of the last place).</summary>
    Local,
}
